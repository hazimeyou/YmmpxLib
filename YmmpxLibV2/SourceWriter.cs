using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace YmmpxLibV2;

public static partial class YmmpxV2Writer
{
    /// <summary>Writes an explicit allowlist. Unlisted resources are excluded. Approval receives the final
    /// text before publication. Use the supplied settings instead of request.Options.</summary>
    public static async Task WriteWithSourcesAsync(YmmpxV2WriteRequest request, SharedDataStore store,
        SharedSettings settings, IEnumerable<SourceChoice> choices, Func<SourcePreview, bool> approve,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approve);
        if (request.Options is not null) throw new ArgumentException("Use the shared settings for this operation.");
        var selected = choices.ToArray();
        var effective = settings.Resolve();
        var options = store.CreateWriteOptions(effective);
        var catalog = new Dictionary<Guid, DependencyInfo>();
        if (selected.Any(c => c.Mode == SourceMode.LinkOnly))
        {
            var snapshot = await store.LoadCatalogAsync(cancellationToken).ConfigureAwait(false);
            if (request.SourceCatalogRevision is { } expected && snapshot.Revision != expected)
                throw new SharedDataConflictException();
            catalog = snapshot.Value.ToDictionary(d => d.Id);
        }
        await WriteCoreAsync(request with { Options = options },
            new Export(selected, catalog, effective.AllowSourceLinks, approve), cancellationToken).ConfigureAwait(false);
    }

    private sealed record Export(SourceChoice[] Choices, Dictionary<Guid, DependencyInfo> Catalog,
        bool Allowed, Func<SourcePreview, bool> Approve)
    {
        private readonly List<SourceLink> links = [];
        private readonly Dictionary<string, string> replacements = new(StringComparer.Ordinal);

        private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> untouched = new(StringComparer.Ordinal);

        internal async Task PrepareAsync(JsonNode root, string folder, List<SourceReference> sources,
            HashSet<string> excluded, Func<string, bool>? isPrivate, CancellationToken token)
        {
            var paths = SourceDocument.Paths(root.ToJsonString());
            var index = new SourceDocument.TargetIndex(paths);
            var comparer = ProjectResourceReferenceMapper.GetPathComparer();
            var include = new HashSet<string>(comparer);
            var claimed = new HashSet<string>(comparer);
            var omitted = new HashSet<string>(StringComparer.Ordinal);
            var catalogIds = new HashSet<Guid>();
            var blocked = new HashSet<string>(excluded, comparer);
            var groups = sources.Where(s => s.Frames?.Count >= 2).SelectMany(s => s.Frames!).ToHashSet(comparer);
            // A missing representative must not turn its remaining frames into unrelated singles.
            foreach (var video in paths.Where(p => p.Video && Path.GetExtension(p.Path).Equals(".png", StringComparison.OrdinalIgnoreCase)))
                if (ResolvePath(folder, video.Path) is { } videoPath && !File.Exists(videoPath) &&
                    Directory.Exists(Path.GetDirectoryName(videoPath)))
                    groups.UnionWith(FindSequence(videoPath));
            foreach (var choice in Choices)
            {
                token.ThrowIfCancellationRequested();
                if (!Enum.IsDefined(choice.Mode) || (choice.Fields & ~(SourceFields)15) != 0)
                    throw new ArgumentException("Unknown source choice.");
                DependencyInfo? item = null;
                if (choice.Mode == SourceMode.LinkOnly)
                {
                    if (links.Count >= 1000) throw new InvalidDataException("Too many linked sources.");
                    if (!Allowed || choice.Provider is null || choice.CatalogId is not { } id ||
                        !catalogIds.Add(id) || !Catalog.TryGetValue(id, out item))
                        throw new ArgumentException("Source not enabled, missing or selected twice.");
                }
                else if (choice.CatalogId is not null || choice.Provider is not null || choice.Fields != SourceFields.None)
                    throw new ArgumentException("Only links can publish metadata.");

                var key = $"asset-{Guid.NewGuid():N}";
                var targets = Array.Empty<string>();
                SourceFrame[]? frames = null;
                var identity = choice.Fields.HasFlag(SourceFields.Identity);
                if (item?.Kind is DependencyKind.Plugin or DependencyKind.Font)
                {
                    if (choice.Reference is not null) throw new ArgumentException("Unexpected file target.");
                }
                else
                {
                    var reference = choice.Reference ?? throw new ArgumentException("Missing FilePath.");
                    var matches = index.References[SourceDocument.Key(reference)].ToArray();
                    if (matches.Length == 0 || matches.Any(p => p.Path != reference))
                        throw new ArgumentException("Missing or ambiguous project reference.");
                    targets = matches.Select(p => p.Pointer).ToArray();
                    var path = ResolvePath(folder, reference) ?? throw new ArgumentException("Invalid FilePath.");
                    var source = sources.FirstOrDefault(s => comparer.Equals(s.SourcePath, path) && s.Frames?.Count >= 2);
                    var members = source?.Frames ?? [path];
                    if (!members.Contains(path, comparer) || members.Any(f => !claimed.Add(f)) ||
                        (source is null && groups.Contains(path)))
                        throw new ArgumentException("Partial or conflicting sequence or duplicate source.");
                    if (choice.Mode == SourceMode.File)
                    {
                        if (members.Any(f => excluded.Contains(f) || !File.Exists(f)) ||
                            !sources.Any(s => comparer.Equals(s.SourcePath, path)))
                            throw new ArgumentException("File unavailable or excluded.");
                        if (matches.Any(p => p.Video) && Regex.IsMatch(path, @"[0-9]\.[pP][nN][gG]$") && source is null)
                            throw new InvalidDataException("Incomplete numbered video sequence.");
                        files.Add(reference, path);
                        include.UnionWith(members);
                        continue;
                    }
                    blocked.UnionWith(members);
                    if (choice.Mode == SourceMode.Exclude)
                    {
                        omitted.Add(reference);
                        continue;
                    }
                    if (members.Any(f => isPrivate?.Invoke(f) == true))
                        throw new ArgumentException("Private data cannot be linked.");
                    if (source is not null)
                    {
                        if (!identity) throw new InvalidDataException("All frame identities must be approved.");
                        var list = new List<SourceFrame>();
                        foreach (var frame in members)
                        {
                            var info = await ResourceIdentity.CreateAsync(frame, token).ConfigureAwait(false);
                            list.Add(new(info.FileName, info.Length, info.Sha256));
                        }
                        frames = list.OrderBy(f => long.Parse(Regex.Match(Path.GetFileNameWithoutExtension(f.FileName),
                            "[0-9]+$").Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    }
                    if (identity && File.Exists(path))
                    {
                        var actual = await ResourceIdentity.CreateAsync(path, token).ConfigureAwait(false);
                        if (actual.Length != item!.Length || !actual.Sha256.Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Selected catalog identity does not match project file.");
                    }
                    replacements.Add(reference, $"external/{key}/{SourceDocument.Name(reference)}");
                }
                if (identity && (item!.Length is null || item.Sha256 is null))
                    throw new InvalidDataException("Cannot export an incomplete identity.");
                var license = choice.Fields.HasFlag(SourceFields.License);
                var commons = choice.Provider == SourceProvider.NiconiCommons;
                links.Add(new(key, SourceMode.LinkOnly, item!.Kind, item.Name, choice.Provider!.Value,
                    item.SourceStatus, targets, item.SourceUrl, commons ? item.CommonsId : null,
                    choice.Fields.HasFlag(SourceFields.Author) ? item.Author : null,
                    choice.Fields.HasFlag(SourceFields.Version) ? item.Version : null,
                    license ? item.License : null, license ? item.Redistribution : null,
                    identity ? item.Length : null, identity ? item.Sha256 : null, frames));
            }

            foreach (var target in paths)
            {
                if (files.ContainsKey(target.Path) || replacements.ContainsKey(target.Path)) continue;
                untouched.Add(target.Pointer, target.Path);
                if (ResolvePath(folder, target.Path) is { } path)
                {
                    if (claimed.Contains(path) && !omitted.Contains(target.Path))
                        throw new InvalidDataException("Unselected alias of a selected reference.");
                    blocked.Add(path);
                }
            }
            var aliases = PackageOutputInputGuard.CreateAliasMatcher(blocked.Where(File.Exists));
            if (include.Any(f => blocked.Contains(f) || aliases(f)))
                throw new InvalidDataException("File aliases an excluded or linked resource.");
            sources.RemoveAll(s => !include.Contains(s.SourcePath));
            sources.Sort((a, b) => (b.Frames?.Count ?? 0).CompareTo(a.Frames?.Count ?? 0));
            if (sources.Any(s => s.Frames?.Count >= 2 && !s.Frames.All(include.Contains)))
                throw new InvalidDataException("Partial sequence.");
        }

        internal string? Finish(JsonNode root, List<PackageEntry> entries, PackageManifest manifest, CancellationToken token)
        {
            var byPath = entries.ToDictionary(e => e.SourcePath, ProjectResourceReferenceMapper.GetPathComparer());
            foreach (var (reference, path) in files)
            {
                var entry = byPath[path];
                if (entry.Manifest.GroupId is { } group)
                    SequenceFrames.Order(manifest.Resources.Where(r => r.GroupId == group).ToArray(), reference, entry.Manifest);
                replacements.Add(reference, entry.PackagePath);
            }
            ProjectFilePathRewriter.Rewrite(root, path => replacements.GetValueOrDefault(path), token);
            var project = root.ToJsonString(ProjectJson);
            var bundled = manifest.Resources.Select(r => SourceDocument.Key(r.PackagePath)).ToHashSet();
            foreach (var target in SourceDocument.Paths(project))
                if (untouched.TryGetValue(target.Pointer, out var previous) &&
                    (target.Path != previous || bundled.Contains(SourceDocument.Key(target.Path.Trim()))))
                    throw new InvalidDataException("Unselected target collides with packaged file.");
            string? json = null;
            if (links.Count > 0)
            {
                var document = new SourceDocument(1, links);
                document.Validate(project, manifest);
                json = JsonSerializer.Serialize(document, SourceDocument.Json);
                if (Encoding.UTF8.GetByteCount(json) > SourceDocument.Limit)
                    throw new InvalidDataException("Source list exceeds 1 MiB.");
            }
            token.ThrowIfCancellationRequested();
            if (!Approve(new(project, json, manifest.Resources.Select(r => r.PackagePath).ToArray())))
                throw new OperationCanceledException("Project sharing was not approved.");
            return json;
        }
    }
}
