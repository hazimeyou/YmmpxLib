using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace YmmpxLibV2;

/// <summary>Preview of one selected reference and the number of FilePath fields it changes.</summary>
public sealed record ResourceRecoveryChange(string OriginalReference, string Destination, int Occurrences);

/// <summary>Immutable preview and all-or-nothing application of explicitly selected local resources.</summary>
public sealed class ResourceRecoveryPlan
{
    private readonly ResourceRecoverySelection[] selections;
    /// <summary>Proposed substitutions, not proof that the files still match.</summary>
    public IReadOnlyList<ResourceRecoveryChange> Changes { get; }
    /// <summary>Proposed project copy, including PSD layer synchronization. Revalidate with ApplyAsync before use.</summary>
    public LoadedYmmpxProject Preview { get; }

    private ResourceRecoveryPlan(ResourceRecoverySelection[] selections, ResourceRecoveryChange[] changes, LoadedYmmpxProject preview)
    {
        this.selections = selections;
        Changes = Array.AsReadOnly(changes);
        Preview = preview;
    }

    /// <summary>Binds selections to the supplied project snapshot. Rejects duplicate, absent and ambiguous references.</summary>
    public static ResourceRecoveryPlan Create(LoadedYmmpxProject project, IEnumerable<ResourceRecoverySelection> selections,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(selections);
        cancellationToken.ThrowIfCancellationRequested();
        var items = selections.ToArray();
        if (items.Length == 0) throw new ArgumentException("At least one selection is required.");
        var comparer = ProjectResourceReferenceMapper.GetPathComparer();
        var indexes = new Dictionary<string, int>(comparer);
        var counts = new int[items.Length];
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Length; i++)
        {
            var choice = items[i] ?? throw new ArgumentException("A selection is missing.");
            if (choice.Search.SourceProject is { } snapshot && snapshot != project.Content)
                throw new InvalidDataException("Source recovery requires the project used during search.");
            if (!indexes.TryAdd(Key(choice.Search.OriginalReference), i))
                throw new ArgumentException("A project reference was selected more than once.");
            var resource = choice.Candidates[0].Resource;
            if (resource.Kind == ManifestResourceKind.ImageSequence)
            {
                var folder = Path.GetDirectoryName(choice.Destination)!;
                if (groups.TryGetValue(resource.GroupId!, out var prior) && !comparer.Equals(folder, prior))
                    throw new ArgumentException("The same sequence cannot be split between directories.");
                groups[resource.GroupId!] = folder;
            }
        }

        var root = JsonNode.Parse(project.Content, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false })
            ?? throw new JsonException("Empty project.");
        ProjectFilePathRewriter.Rewrite(root,
            path => indexes.TryGetValue(Key(path), out var i) ? items[i].Destination : null,
            cancellationToken, (obj, path, destination) =>
            {
                var index = indexes[Key(path)];
                if (obj["$type"] is JsonValue type && type.TryGetValue<string>(out var text) &&
                    text.StartsWith("YukkuriMovieMaker.Project.Items.VideoItem,", StringComparison.Ordinal) &&
                    (IsNumberedPng(path) || IsNumberedPng(destination)) &&
                    items[index].Candidates[0].Resource.Kind != ManifestResourceKind.ImageSequence)
                    throw new InvalidDataException("A numbered video PNG requires an explicit complete sequence.");
                counts[index]++;
            });
        var changes = new ResourceRecoveryChange[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            if (counts[i] == 0) throw new ArgumentException("Selected reference is not a project FilePath.");
            changes[i] = new(items[i].Search.OriginalReference, items[i].Destination, counts[i]);
        }
        var preview = project with { Content = root.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) };
        return new(items, changes, preview);
    }

    // Do not trim or match by basename: a distinct unselected reference must stay distinct.
    private static string Key(string path) => path.Replace('\\', '/');

    private static bool IsNumberedPng(string path) =>
        Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileNameWithoutExtension(path) is { Length: > 0 } stem && char.IsAsciiDigit(stem[^1]);

    /// <summary>Rechecks all selected files and returns a resolved copy without writing any project or resource.</summary>
    public async Task<YmmpxProjectResolutionResult> ApplyAsync(CancellationToken cancellationToken = default)
    {
        await VerifyAsync(null, cancellationToken).ConfigureAwait(false);
        return new(Preview, Changes.Sum(change => change.Occurrences));
    }

    /// <summary>Publishes a new .ymmp after revalidation. The parent must exist. Never replaces a file.</summary>
    public async Task SaveCopyAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();
        var destination = Path.GetFullPath(outputPath);
        if (!Path.GetExtension(destination).Equals(".ymmp", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a new .ymmp path.", nameof(outputPath));
        if (OperatingSystem.IsWindows()) PackagePathValidator.ValidateWindowsOutput(destination);
        var guard = new PackageOutputInputGuard(destination);
        if (guard.Exists) throw new IOException("The output already exists.");
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.tmp");
        PackageOutputInputGuard? staged = null;
        try
        {
            await VerifyAsync(async () =>
            {
                guard.Validate();
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                {
                    staged = new PackageOutputInputGuard(temp);
                    await output.WriteAsync(Encoding.UTF8.GetBytes(Preview.Content), cancellationToken).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                guard.Validate();
                staged.RequireOriginal(temp);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temp, destination, overwrite: false);
                staged = null;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { staged?.TryDelete(temp); }
    }

    private async Task VerifyAsync(Func<Task>? publish, CancellationToken token)
    {
        // Retain read handles through publication so Windows denies concurrent writes and deletes.
        var opened = new List<(FileStream Stream, PackageOutputInputGuard Identity)>();
        try
        {
            foreach (var selection in selections)
            {
                foreach (var candidate in selection.Candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var identity = new PackageOutputInputGuard(candidate.Path);
                    var file = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
                    opened.Add((file, identity));
                    if (file.Length != candidate.Resource.Length ||
                        Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)) != candidate.Resource.Sha256)
                        throw new InvalidDataException("Selected file no longer matches its expected content.");
                }
            }
            foreach (var selection in selections)
            {
                token.ThrowIfCancellationRequested();
                if (selection.Candidates[0].Resource.Kind == ManifestResourceKind.ImageSequence)
                    SequenceFrames.ValidateSelection(selection.Candidates);
            }
            token.ThrowIfCancellationRequested();
            foreach (var (file, identity) in opened)
            {
                token.ThrowIfCancellationRequested();
                identity.RequireOriginal(file.Name);
            }
            token.ThrowIfCancellationRequested();
            if (publish is not null) await publish().ConfigureAwait(false);
        }
        finally
        {
            foreach (var (file, _) in opened) file.Dispose();
        }
    }
}
