using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace YmmpxLibV2;

/// <summary>Describes one v2 package write operation.</summary>
public sealed record YmmpxV2WriteRequest(string ProjectPath, string OutputPath, bool Overwrite = false)
{
    /// <summary>When supplied, source output must use this exact catalog revision.</summary>
    public Guid? SourceCatalogRevision { get; init; }

    /// <summary>Gets optional consumer controls for resource selection, package-project UI settings, and progress.</summary>
    public YmmpxV2WriteOptions? Options { get; init; }
}

/// <summary>Controls optional behavior of <see cref="YmmpxV2Writer"/>.</summary>
public sealed class YmmpxV2WriteOptions
{
    internal Func<string, bool>? ExcludePath { get; init; }
    internal SharedDataStore? Store { get; init; }

    /// <summary>Gets resource paths excluded from the package. Paths are resolved relative to the project when not absolute.</summary>
    public IReadOnlyCollection<string> ExcludedResources { get; init; } = Array.Empty<string>();

    /// <summary>Gets whether root project UI settings (<c>LayoutXml</c> and <c>ToolStates</c>) are stored. The default preserves v1 behavior.</summary>
    public bool IncludeProjectUiSettings { get; init; } = true;

    /// <summary>Gets the optional progress receiver. Exceptions from it are propagated to the caller.</summary>
    public IProgress<YmmpxV2WriteProgress>? Progress { get; init; }
}

/// <summary>Identifies a writer progress stage without embedding UI text in the Core library.</summary>
public enum YmmpxV2WriteStage
{
    /// <summary>Finding eligible resource references.</summary>
    DiscoveringResources,
    /// <summary>Preparing the package project copy.</summary>
    ProcessingProject,
    /// <summary>Calculating one resource identity.</summary>
    HashingResource,
    /// <summary>Writing descriptor, manifest, and project entries.</summary>
    WritingPackage,
    /// <summary>Writing one resource entry.</summary>
    WritingResource,
    /// <summary>Finishing the temporary package.</summary>
    Finalizing,
    /// <summary>The completed package was moved to its destination.</summary>
    Completed
}

/// <summary>Reports the current writer stage and resource count.</summary>
public sealed record YmmpxV2WriteProgress(YmmpxV2WriteStage Stage, int Current, int Total, string? ResourceName = null)
{
    /// <summary>Gets the completed fraction, or zero when a stage has no resource count.</summary>
    public double Fraction => Total == 0 ? 0 : Math.Clamp((double)Current / Total, 0, 1);
}

/// <summary>Creates YMMPX Format 2.0 packages without modifying the source project.</summary>
public static partial class YmmpxV2Writer
{
    /// <summary>Creates a v2 package containing the project, descriptor, manifest, and referenced local resources.</summary>
    public static Task WriteAsync(YmmpxV2WriteRequest request, CancellationToken cancellationToken = default) =>
        WriteCoreAsync(request, null, cancellationToken);

    private static readonly JsonSerializerOptions ProjectJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static async Task WriteCoreAsync(YmmpxV2WriteRequest request, Export? export, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var projectPath = Path.GetFullPath(request.ProjectPath);
        var outputPath = Path.GetFullPath(request.OutputPath);
        var options = request.Options ?? new YmmpxV2WriteOptions();
        cancellationToken.ThrowIfCancellationRequested();
        var isPrivate = options.Store?.CreatePrivatePathCheck();
        if (isPrivate?.Invoke(projectPath) == true || isPrivate?.Invoke(outputPath) == true)
            throw new ArgumentException("The shared data directory cannot contain the input project or output archive.");
        if (!File.Exists(projectPath)) throw new FileNotFoundException("Project file was not found.", projectPath);
        if (OperatingSystem.IsWindows())
            PackagePathValidator.ValidateWindowsOutput(outputPath);
        var guard = new PackageOutputInputGuard(outputPath);
        if (guard.Exists && !request.Overwrite) throw new IOException($"Output already exists: {outputPath}");
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        var raw = await File.ReadAllTextAsync(projectPath, cancellationToken).ConfigureAwait(false);
        var root = JsonNode.Parse(raw, documentOptions: new() { AllowDuplicateProperties = export is null }) ?? throw new InvalidDataException("Project JSON is empty.");

        var excluded = NormalizeExcluded(options.ExcludedResources, projectDirectory);
        var protectedPaths = new HashSet<string>(StringComparer.Ordinal) { projectPath };
        var sources = new List<SourceReference>();
        Collect(root, projectDirectory, sources, protectedPaths, cancellationToken);
        // Exclusion affects packaging only. Even a skipped sequence is still source data.
        if (options.ExcludePath is { } exclude)
            excluded.UnionWith(protectedPaths.Where(path => exclude(path) || isPrivate?.Invoke(path) == true));
        guard.Protect(protectedPaths.Concat(excluded));
        Report(options, YmmpxV2WriteStage.DiscoveringResources, 0, 0);
        if (export is not null)
        {
            if (!options.IncludeProjectUiSettings) RemoveProjectUiSettings(root);
            await export.PrepareAsync(root, projectDirectory, sources, excluded, isPrivate, cancellationToken).ConfigureAwait(false);
        }
        sources.RemoveAll(item => excluded.Contains(item.SourcePath));
        Report(options, YmmpxV2WriteStage.ProcessingProject, 0, sources.Count);
        if (!options.IncludeProjectUiSettings) RemoveProjectUiSettings(root);
        var entries = await CreateEntriesAsync(sources, excluded, options, cancellationToken).ConfigureAwait(false);
        if (export is null) ReplaceFilePaths(root, entries, projectDirectory, cancellationToken);
        var manifest = new PackageManifest(entries.Select(entry => entry.Manifest), new PackageManifestProject("project.ymmp", Path.GetFileName(projectPath)));
        var sidecar = export?.Finish(root, entries, manifest, cancellationToken);
        var temporary = Path.Combine(Path.GetDirectoryName(outputPath)!, $".{Guid.NewGuid():N}.tmp");
        PackageOutputInputGuard? staged = null;
        try
        {
            guard.Validate();
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = new PackageOutputInputGuard(temporary);
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    Report(options, YmmpxV2WriteStage.WritingPackage, 0, entries.Count);
                    await WriteTextAsync(archive, YmmpxFormatDescriptor.FileName,
                        YmmpxFormatDescriptorSerializer.Serialize(new YmmpxFormatDescriptor(2, 0, PackageManifest.FileName)), cancellationToken).ConfigureAwait(false);
                    await WriteTextAsync(archive, PackageManifest.FileName, PackageManifestSerializer.Serialize(manifest), cancellationToken).ConfigureAwait(false);
                    await WriteTextAsync(archive, "project.ymmp", root.ToJsonString(ProjectJson), cancellationToken).ConfigureAwait(false);
                    if (sidecar is not null)
                        await WriteTextAsync(archive, SourceDocument.Entry, sidecar, cancellationToken).ConfigureAwait(false);
                    var current = 0;
                    foreach (var entry in entries.OrderBy(entry => entry.PackagePath, StringComparer.Ordinal))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var zipEntry = archive.CreateEntry(entry.PackagePath, CompressionLevel.Optimal);
                        await using var input = new FileStream(entry.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, true);
                        await using var output = zipEntry.Open();
                        await VerifiedCopy.CopyAsync(input, output, entry.Manifest.Length, entry.Manifest.Sha256, cancellationToken).ConfigureAwait(false);
                        Report(options, YmmpxV2WriteStage.WritingResource, ++current, entries.Count, entry.Manifest.FileName);
                    }
                }
                file.Flush();
                Report(options, YmmpxV2WriteStage.Finalizing, entries.Count, entries.Count);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var replace = guard.Validate();
            cancellationToken.ThrowIfCancellationRequested();
            staged.RequireOriginal(temporary);
            File.Move(temporary, outputPath, request.Overwrite && replace);
            staged = null;
            Report(options, YmmpxV2WriteStage.Completed, entries.Count, entries.Count);
        }
        finally { staged?.TryDelete(temporary); }
    }

    private static void Collect(JsonNode? node, string baseDirectory, List<SourceReference> values, HashSet<string> protectedPaths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (node is JsonObject obj)
        {
            var type = obj["$type"]?.GetValue<string>();
            var video = type?.StartsWith("YukkuriMovieMaker.Project.Items.VideoItem,", StringComparison.Ordinal) == true;
            foreach (var property in obj)
            {
                var filePath = property.Key.Equals("FilePath", StringComparison.OrdinalIgnoreCase);
                if ((filePath || property.Key.Equals("EnableLayersFilePath", StringComparison.OrdinalIgnoreCase)) &&
                    property.Value is JsonValue value && value.TryGetValue<string>(out var reference) && !string.IsNullOrWhiteSpace(reference))
                {
                    var source = ResolvePath(baseDirectory, reference);
                    if (source is null) continue;
                    protectedPaths.Add(source);
                    if (!filePath) continue;
                    List<string>? frames = null;
                    if (video && Path.GetExtension(source).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(Path.GetDirectoryName(source)))
                    {
                        frames = FindSequence(source);
                        protectedPaths.UnionWith(frames);
                    }
                    if (File.Exists(source)) values.Add(new SourceReference(source, frames));
                }
                else Collect(property.Value, baseDirectory, values, protectedPaths, token);
            }
        }
        else if (node is JsonArray array) foreach (var child in array) Collect(child, baseDirectory, values, protectedPaths, token);
    }

    private static string? ResolveExisting(string baseDirectory, string reference)
    {
        var path = ResolvePath(baseDirectory, reference);
        return File.Exists(path) ? path : null;
    }

    private static string? ResolvePath(string baseDirectory, string reference)
    {
        try { return Path.GetFullPath(Path.IsPathRooted(reference) ? reference : Path.Combine(baseDirectory, reference)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static async Task<List<PackageEntry>> CreateEntriesAsync(List<SourceReference> references, IReadOnlySet<string> excluded, YmmpxV2WriteOptions options, CancellationToken token)
    {
        var sourceToEntry = new Dictionary<string, PackageEntry>(ProjectResourceReferenceMapper.GetPathComparer());
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sequenceIndex = 0;
        foreach (var reference in references)
        {
            token.ThrowIfCancellationRequested();
            if (sourceToEntry.ContainsKey(reference.SourcePath)) continue;
            if (reference.Frames is { Count: >= 2 } frames)
            {
                // A sequence is atomic: excluding any frame leaves the representative FilePath untouched.
                if (frames.Any(excluded.Contains))
                    continue;
                var group = $"sequence_{++sequenceIndex}";
                foreach (var frame in frames)
                {
                    if (sourceToEntry.ContainsKey(frame)) continue;
                    var path = $"resources/{group}/{Path.GetFileName(frame)}";
                    sourceToEntry[frame] = await CreateEntryAsync(frame, path, ManifestResourceKind.ImageSequence, group, options, sourceToEntry.Count, references.Count, token).ConfigureAwait(false);
                }
                continue;
            }
            var fileName = UniqueName(Path.GetFileName(reference.SourcePath), names);
            sourceToEntry[reference.SourcePath] = await CreateEntryAsync(reference.SourcePath, $"resources/{fileName}", DetectKind(reference.SourcePath), null, options, sourceToEntry.Count, references.Count, token).ConfigureAwait(false);
        }
        return sourceToEntry.Values.ToList();
    }

    private static async Task<PackageEntry> CreateEntryAsync(string source, string packagePath, ManifestResourceKind kind, string? group, YmmpxV2WriteOptions options, int current, int total, CancellationToken token)
    {
        Report(options, YmmpxV2WriteStage.HashingResource, current, total, Path.GetFileName(source));
        var identity = await ResourceIdentity.CreateAsync(source, token).ConfigureAwait(false);
        return new PackageEntry(source, packagePath, new PackageManifestResource(null, identity.FileName, identity.Length, identity.Sha256, packagePath, kind, group));
    }

    private static HashSet<string> NormalizeExcluded(IEnumerable<string>? paths, string projectDirectory)
    {
        var result = new HashSet<string>(ProjectResourceReferenceMapper.GetPathComparer());
        if (paths is null) return result;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var resolved = ResolveExisting(projectDirectory, path);
            if (resolved is not null) result.Add(resolved);
        }
        return result;
    }

    private static void RemoveProjectUiSettings(JsonNode root)
    {
        if (root is JsonObject obj) { obj.Remove("LayoutXml"); obj.Remove("ToolStates"); }
    }

    private static void Report(YmmpxV2WriteOptions options, YmmpxV2WriteStage stage, int current, int total, string? resourceName = null) =>
        options.Progress?.Report(new YmmpxV2WriteProgress(stage, current, total, resourceName));

    internal static List<string> FindSequence(string source)
    {
        var directory = Path.GetDirectoryName(source)!; var name = Path.GetFileNameWithoutExtension(source);
        var match = System.Text.RegularExpressions.Regex.Match(name, "^(.*?)(\\d+)$");
        if (!match.Success) return [];
        var prefix = match.Groups[1].Value;
        return Directory.EnumerateFiles(directory, "*.png").Where(path => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(path), $"^{System.Text.RegularExpressions.Regex.Escape(prefix)}\\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string UniqueName(string name, ISet<string> used)
    {
        var baseName = Path.GetFileNameWithoutExtension(name); var ext = Path.GetExtension(name); var candidate = name; var index = 2;
        while (!used.Add(candidate)) candidate = $"{baseName}_{index++}{ext}";
        return candidate;
    }
    private static ManifestResourceKind DetectKind(string path) => Path.GetExtension(path).ToLowerInvariant() switch { ".png" or ".jpg" or ".jpeg" => ManifestResourceKind.Image, ".wav" or ".mp3" => ManifestResourceKind.Audio, ".mp4" or ".avi" => ManifestResourceKind.Video, ".psd" => ManifestResourceKind.Psd, _ => ManifestResourceKind.File };
    private static void ReplaceFilePaths(JsonNode node, IReadOnlyList<PackageEntry> entries, string projectDirectory, CancellationToken token)
    {
        var map = entries.ToDictionary(entry => entry.SourcePath, entry => entry.PackagePath, ProjectResourceReferenceMapper.GetPathComparer());
        ProjectFilePathRewriter.Rewrite(node, reference =>
        {
            var source = ResolveExisting(projectDirectory, reference);
            return source is null ? null : map.GetValueOrDefault(source);
        }, token);
    }

    private static async Task WriteTextAsync(ZipArchive archive, string path, string text, CancellationToken token)
    { var entry = archive.CreateEntry(path); await using var stream = entry.Open(); await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, false); await writer.WriteAsync(text.AsMemory(), token).ConfigureAwait(false); }
    private sealed record SourceReference(string SourcePath, List<string>? Frames);
    private sealed record PackageEntry(string SourcePath, string PackagePath, PackageManifestResource Manifest);
}

/// <summary>Reads supported Format 2.0 packages into the common package session.</summary>
public static class YmmpxV2Reader
{
    /// <summary>Opens a supported v2 package without extracting it.</summary>
    public static async Task<YmmpxPackageSession> OpenAsync(Stream package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var detection = await YmmpxFormatDetector.DetectAsync(package, cancellationToken).ConfigureAwait(false);
        if (detection.Status != YmmpxFormatDetectionStatus.SupportedV2) throw new InvalidDataException("The package is not supported YMMPX Format 2.0.");
        package.Seek(0, SeekOrigin.Begin); ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(package, ZipArchiveMode.Read, true);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                var path = PackagePathValidator.ValidateEntry(entry.FullName);
                if (path is not null && !entries.TryAdd(path, entry))
                    throw new InvalidDataException($"Duplicate entry: {path}");
            }
            var manifestEntry = entries.TryGetValue(PackageManifest.FileName, out var value) ? value : throw new InvalidDataException("Manifest is missing.");
            var manifest = PackageManifestSerializer.Deserialize(await ReadTextAsync(manifestEntry, 64L * 1024 * 1024, cancellationToken).ConfigureAwait(false));
            var projectPackagePath = manifest.Project?.PackagePath ?? "project.ymmp";
            var projectEntry = entries.TryGetValue(projectPackagePath, out value) ? value : throw new InvalidDataException("Project is missing.");
            var project = await ReadTextAsync(projectEntry, LegacyV1Reader.MaxProjectLength, cancellationToken).ConfigureAwait(false);
            foreach (var resource in manifest.Resources) if (!entries.TryGetValue(resource.PackagePath, out var zip) || zip.Length != resource.Length) throw new InvalidDataException($"Manifest resource is missing or mismatched: {resource.PackagePath}");
            var loadedProject = new LoadedYmmpxProject(projectEntry.FullName, project)
            {
                OriginalFileName = manifest.Project?.OriginalFileName ?? Path.GetFileName(projectEntry.FullName)
            };
            var sources = await SourceReader.ReadAsync(entries, manifest, project, cancellationToken).ConfigureAwait(false);
            var loaded = new LoadedYmmpxPackage(LoadedYmmpxSourceFormat.V2, loadedProject, manifest.Resources.Select(resource => new LoadedYmmpxResource(resource.PackagePath, resource.FileName, resource.Length, resource.Kind, resource.GroupId) { Sha256 = resource.Sha256 }).ToArray(), [])
            { Sources = sources, ProjectReferences = manifest.Resources.Select(resource => new ProjectResourceReference(resource.PackagePath, resource.PackagePath)).ToArray() };
            var session = new YmmpxPackageSession(loaded, archive, entries, package); archive = null; return session;
        }
        finally { archive?.Dispose(); }
    }
    private static async Task<string> ReadTextAsync(ZipArchiveEntry entry, long limit, CancellationToken token)
    { if(entry.Length>limit) throw new InvalidDataException("Metadata is too large."); await using var stream=entry.Open(); using var reader=new StreamReader(stream, new UTF8Encoding(false,true), true); return await reader.ReadToEndAsync(token).ConfigureAwait(false); }
}
