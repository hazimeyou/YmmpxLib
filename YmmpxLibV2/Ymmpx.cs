namespace YmmpxLibV2;

/// <summary>Safe file operations. New packages use format 2.0. Input files are never overwritten.</summary>
public static class Ymmpx
{
    /// <summary>Opens the environment store from the absolute local user/plugin directory. Does not migrate data.</summary>
    public static SharedDataStore OpenStore(string pluginDirectory)
    {
        if (!Path.IsPathFullyQualified(pluginDirectory) || pluginDirectory.StartsWith(@"\\") ||
            pluginDirectory.StartsWith("//"))
            throw new InvalidOperationException("ローカルのプラグイン保存先を確認できません。");
        var root = new DirectoryInfo(pluginDirectory);
        if (!root.Name.Equals("plugin", StringComparison.OrdinalIgnoreCase) ||
            root.Parent?.Name.Equals("user", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidOperationException("この環境の user/plugin を確認できません。");
        var previous = Path.Combine(root.FullName, "YmmpxLibV2Plugin", "Data");
        PackageOutputInputGuard.EnsureNoLinks(previous);
        try
        {
            _ = File.GetAttributes(previous);
            throw new IOException("旧 YmmpxLibV2Plugin/Data を確認しました。バックアップと移行を完了して旧配置を退避してください。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        return new(Path.Combine(root.FullName, "YmmpxLibPlugin", "Data", "v2"));
    }

    /// <summary>Writes only selected resources after approval of the final project, links and file list.
    /// Uses the store settings and a revision-checked catalog. The callback may run on a worker thread.</summary>
    public static async Task PackAsync(string projectPath, string outputPath, SharedDataStore store,
        IEnumerable<SourceChoice> choices, Func<SourcePreview, bool> approve, CancellationToken cancellationToken = default)
    {
        var selected = choices.ToArray();
        var settings = await store.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var request = new YmmpxV2WriteRequest(projectPath, outputPath);
        if (selected.Any(c => c.Mode == SourceMode.LinkOnly))
        {
            var catalog = await store.LoadCatalogAsync(cancellationToken).ConfigureAwait(false);
            request = request with { SourceCatalogRevision = catalog.Revision };
        }
        await YmmpxV2Writer.WriteWithSourcesAsync(request, store, settings.Value, selected, approve, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Classifies the header only, including invalid, unknown and future formats.</summary>
    public static async Task<YmmpxFormatDetectionResult> DetectAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        await using var input = OpenInput(packagePath);
        return await YmmpxFormatDetector.DetectAsync(input, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads project, resource metadata and external sources without extracting or verifying file contents.</summary>
    public static async Task<LoadedYmmpxPackage> InspectAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        await using var input = OpenInput(packagePath);
        var detection = await YmmpxFormatDetector.DetectAsync(input, cancellationToken).ConfigureAwait(false);
        await using var session = await OpenAsync(input, detection, cancellationToken).ConfigureAwait(false);
        return session.Package;
    }

    /// <summary>Restores a project copy and bundled files without replacing existing files or following external links.</summary>
    /// <exception cref="YmmpxFormatException">The format detector rejected the input.</exception>
    public static async Task<YmmpxExtractionResult> ExtractAsync(string packagePath, string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        var output = Path.GetFullPath(outputDirectory);
        await using var input = OpenInput(packagePath);
        var detection = await YmmpxFormatDetector.DetectAsync(input, cancellationToken).ConfigureAwait(false);
        await using var session = await OpenAsync(input, detection, cancellationToken).ConfigureAwait(false);
        var package = session.Package;
        var references = ProjectResourceReferenceMapper.FromPackage(package);
        var resolution = YmmpxProjectReferenceResolver.ResolveCore(package.Project, references, output,
            detection.ReaderRoute == YmmpxReaderRoute.LegacyV1, cancellationToken);
        var mapped = references.Select(r => ProjectResourceReferenceMapper.NormalizeReference(r.OriginalReference))
            .ToHashSet(ProjectResourceReferenceMapper.GetPathComparer());
        var targeted = package.Sources.Links.SelectMany(l => l.Targets).ToHashSet(StringComparer.Ordinal);
        var unverified = ProjectDependencies.Scan(package.Project.Content).Files
            .Where(f => !targeted.Contains(f.Pointer) && !mapped.Contains(ProjectResourceReferenceMapper.NormalizeReference(f.Reference)))
            .Select(f => f.Reference).Distinct(StringComparer.Ordinal).ToArray();
        await YmmpxPackageExtractor.ExtractAsync(session, output,
            new YmmpxExtractionOptions { ProjectOverride = resolution.Project }, cancellationToken).ConfigureAwait(false);
        return new(detection, package, resolution, unverified, Path.Combine(output, resolution.Project.OriginalFileName));
    }

    private static FileStream OpenInput(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);

    private static Task<YmmpxPackageSession> OpenAsync(Stream input, YmmpxFormatDetectionResult detection,
        CancellationToken token) => detection.ReaderRoute switch
    {
        YmmpxReaderRoute.LegacyV1 => LegacyV1Reader.OpenDetectedAsync(input, token),
        YmmpxReaderRoute.V2 => YmmpxV2Reader.OpenDetectedAsync(input, token),
        _ => throw new YmmpxFormatException(detection)
    };
}

/// <summary>Original metadata, resolved copy, unverified non-link paths and absolute restored project path.
/// Package.Sources still requires explicit review.</summary>
public sealed record YmmpxExtractionResult(YmmpxFormatDetectionResult Detection, LoadedYmmpxPackage Package,
    YmmpxProjectResolutionResult Resolution, IReadOnlyList<string> Unverified, string ProjectFilePath)
{
    /// <summary>True for unverified references, external dependencies or damaged source metadata.
    /// False does not certify plugin availability, font compatibility or permission to redistribute.</summary>
    public bool NeedsReview => Unverified.Count != 0 || Package.Sources.Error is not null || Package.Sources.Links.Count != 0;
}

/// <summary>Header rejection. No fallback to another format is attempted.</summary>
public sealed class YmmpxFormatException(YmmpxFormatDetectionResult detection)
    : IOException($"Unsupported or invalid YMMPX format: {detection.Status}")
{
    /// <summary>Structured reason for rejection.</summary>
    public YmmpxFormatDetectionResult Detection { get; } = detection;
}
