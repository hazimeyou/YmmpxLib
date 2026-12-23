using System.Globalization;

namespace YmmpxLibV2;

/// <summary>Search results for one project reference. Sequence frames are in numeric order.</summary>
public sealed class ResourceRecoverySearch
{
    /// <summary>Exact project reference supplied by the caller.</summary>
    public string OriginalReference { get; }
    /// <summary>One result for a file, or one result per required frame. No candidate is selected automatically.</summary>
    public IReadOnlyList<ResourceRecoveryResult> Results { get; }
    /// <summary>Zero-based index of the frame referenced by the project.</summary>
    public int RepresentativeIndex { get; }
    /// <summary>Catalog ID when the target came from the environment catalog.</summary>
    public Guid? DependencyId { get; }

    private ResourceRecoverySearch(string reference, ResourceRecoveryResult[] results, int representative, Guid? id)
    {
        OriginalReference = reference;
        Results = Array.AsReadOnly(results);
        RepresentativeIndex = representative;
        DependencyId = id;
    }

    /// <summary>Finds candidates for a manifest entry, expanding a sequence to its entire group.</summary>
    public static Task<ResourceRecoverySearch> FindAsync(SharedSettings settings, PackageManifest manifest,
        ProjectResourceReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        var path = PackagePathValidator.NormalizeRelativePath(reference.PackagePath, nameof(reference));
        var matches = manifest.Resources.Where(r => StringComparer.OrdinalIgnoreCase.Equals(r.PackagePath, path)).ToArray();
        if (matches.Length != 1)
            throw new ArgumentException("Expected exactly one manifest entry for the reference.");
        var resource = matches[0];
        if (resource.Kind == ManifestResourceKind.Plugin)
            throw new NotSupportedException("Plugin recovery is not a file relink.");
        if (resource.Kind != ManifestResourceKind.ImageSequence)
            return SearchAsync(settings, reference.OriginalReference, [resource], 0, null, cancellationToken);

        if (resource.GroupId is null)
            throw new InvalidDataException("Missing sequence group ID.");
        var frames = manifest.Resources.Where(r => r.GroupId == resource.GroupId).ToArray();
        var ordered = SequenceFrames.Order(frames, reference.OriginalReference, resource);
        return SearchAsync(settings, reference.OriginalReference, ordered, Array.IndexOf(ordered, resource), null, cancellationToken);
    }

    /// <summary>Searches for an ordinary catalog file with known length and SHA-256, without creating a package.</summary>
    public static Task<ResourceRecoverySearch> FindAsync(SharedSettings settings, DependencyInfo dependency,
        string originalReference, CancellationToken cancellationToken = default)
    {
        return SearchAsync(settings, originalReference, [CatalogResource(dependency, originalReference)], 0, dependency.Id, cancellationToken);
    }

    /// <summary>Searches many catalog entries in input order. Each result still requires explicit selection.</summary>
    public static async Task<IReadOnlyList<ResourceRecoverySearch>> FindBatchAsync(SharedSettings settings,
        IEnumerable<(DependencyInfo Dependency, string OriginalReference)> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        cancellationToken.ThrowIfCancellationRequested();
        var batch = requests.ToArray();
        var resources = batch.Select(item => CatalogResource(item.Dependency, item.OriginalReference)).ToArray();
        var results = await FindResultsAsync(settings, resources, cancellationToken).ConfigureAwait(false);
        return Array.AsReadOnly(batch.Select((item, i) =>
            new ResourceRecoverySearch(item.OriginalReference, [results[i]], 0, item.Dependency.Id)).ToArray());
    }

    private static PackageManifestResource CatalogResource(DependencyInfo dependency, string originalReference)
    {
        ArgumentNullException.ThrowIfNull(dependency);
        dependency.Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(originalReference);
        if (dependency.Kind is DependencyKind.Plugin or DependencyKind.Font)
            throw new NotSupportedException("Plugin and font installation is outside file recovery.");
        if (dependency.Length is not { } length || dependency.Sha256 is null)
            throw new InvalidDataException("Recovery requires a known length and SHA-256.");
        // Local correlation key only. Never add a link-only dependency to the archive manifest.
        var original = Path.IsPathFullyQualified(originalReference) ? originalReference : null;
        return new PackageManifestResource(original, dependency.Name, length, dependency.Sha256,
            $"catalog/{dependency.Id:N}", Path.GetExtension(originalReference).Equals(".psd", StringComparison.OrdinalIgnoreCase)
                ? ManifestResourceKind.Psd : ManifestResourceKind.File);
    }

    internal string? SourceProject { get; set; }

    internal static async Task<ResourceRecoverySearch> SearchAsync(SharedSettings settings, string reference,
        PackageManifestResource[] resources, int representative, Guid? id, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        var results = await FindResultsAsync(settings, resources, token).ConfigureAwait(false);
        return new ResourceRecoverySearch(reference, results, representative, id);
    }

    private static async Task<ResourceRecoveryResult[]> FindResultsAsync(SharedSettings settings,
        PackageManifestResource[] resources, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var scope = settings.Resolve();
        var targets = resources.Select(scope.ForSearch).ToArray();
        var matches = await LocalResourceSearch.FindBatchAsync(targets.Select(r => r.ToResourceIdentity()).ToArray(),
            scope.SearchFolders, token).ConfigureAwait(false);
        return targets.Select((target, i) =>
        {
            var result = ResourceRecoveryService.FromMatches(target, matches[i]);
            return result with { Candidates = Array.AsReadOnly(result.Candidates.ToArray()) };
        }).ToArray();
    }

    /// <summary>Explicitly selects one absolute candidate path per result, in result order.</summary>
    public ResourceRecoverySelection Select(params string[] candidatePaths)
    {
        ArgumentNullException.ThrowIfNull(candidatePaths);
        if (candidatePaths.Length != Results.Count)
            throw new ArgumentException("Select exactly one candidate per required file.");
        var selected = new ResourceRecoveryCandidate[Results.Count];
        for (var i = 0; i < selected.Length; i++)
        {
            selected[i] = Results[i].Candidates.SingleOrDefault(c => c.Path == candidatePaths[i])
                ?? throw new ArgumentException("Path was not among the candidates for this file.");
        }
        var representative = selected[RepresentativeIndex];
        if (representative.Resource.Kind == ManifestResourceKind.ImageSequence)
            SequenceFrames.ValidateSelection(selected);
        else if ((representative.Resource.Kind == ManifestResourceKind.Psd ||
                  Path.GetExtension(OriginalReference).Equals(".psd", StringComparison.OrdinalIgnoreCase)) &&
                 !Path.GetExtension(representative.Path).Equals(".psd", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PSD recovery requires a PSD destination.");
        return new ResourceRecoverySelection(this, selected);
    }
}

/// <summary>One explicit choice, including all frames needed by the representative reference.</summary>
public sealed class ResourceRecoverySelection
{
    /// <summary>The original search, with its project reference and expected identities.</summary>
    public ResourceRecoverySearch Search { get; }
    /// <summary>Chosen candidates in search order.</summary>
    public IReadOnlyList<ResourceRecoveryCandidate> Candidates { get; }
    /// <summary>The only path to substitute for this project reference.</summary>
    public string Destination => Candidates[Search.RepresentativeIndex].Path;

    internal ResourceRecoverySelection(ResourceRecoverySearch search, ResourceRecoveryCandidate[] selected)
    {
        Search = search;
        Candidates = Array.AsReadOnly(selected);
    }
}

internal static class SequenceFrames
{
    private static (string Prefix, long Number) Parse(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var end = stem.Length;
        while (end > 0 && char.IsAsciiDigit(stem[end - 1])) end--;
        if (!Path.GetExtension(name).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            !long.TryParse(stem.AsSpan(end), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            throw new InvalidDataException("Expected a numbered PNG sequence.");
        return (stem[..end], number);
    }

    internal static PackageManifestResource[] Order(PackageManifestResource[] frames, string reference, PackageManifestResource primary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        var comparer = ProjectResourceReferenceMapper.GetPathComparer();
        if (frames.Length < 2 || !comparer.Equals(Path.GetFileName(reference.Replace('\\', '/')), primary.FileName))
            throw new InvalidDataException("Incomplete sequence or incorrect representative.");
        var folder = Path.GetDirectoryName(primary.PackagePath);
        var prefix = Parse(primary.FileName).Prefix;
        var sorted = frames.Select(frame => (Frame: frame, Key: Parse(frame.FileName))).OrderBy(x => x.Key.Number).ToArray();
        for (var i = 0; i < sorted.Length; i++)
        {
            var (frame, key) = sorted[i];
            if (frame.Kind != ManifestResourceKind.ImageSequence || !comparer.Equals(key.Prefix, prefix) ||
                !comparer.Equals(Path.GetDirectoryName(frame.PackagePath), folder) ||
                !comparer.Equals(Path.GetFileName(frame.PackagePath), frame.FileName) ||
                (i > 0 && key.Number - sorted[i - 1].Key.Number != 1))
                throw new InvalidDataException("Inconsistent, duplicate or missing sequence frame.");
        }
        return sorted.Select(x => x.Frame).ToArray();
    }

    internal static void ValidateSelection(IReadOnlyList<ResourceRecoveryCandidate> frames)
    {
        var comparer = ProjectResourceReferenceMapper.GetPathComparer();
        var directory = Path.GetDirectoryName(frames[0].Path)!;
        var names = new HashSet<string>(comparer);
        foreach (var frame in frames)
        {
            if (!comparer.Equals(directory, Path.GetDirectoryName(frame.Path)) ||
                !comparer.Equals(frame.Resource.FileName, Path.GetFileName(frame.Path)) || !names.Add(frame.Resource.FileName))
                throw new InvalidDataException("A sequence must preserve frame names and share one directory.");
        }
        var siblings = YmmpxV2Writer.FindSequence(frames[0].Path);
        if (siblings.Count != names.Count || !names.SetEquals(siblings.Select(path => Path.GetFileName(path))))
            throw new InvalidDataException("Selected directory contains missing or additional frames.");
    }
}
