using System.Text.Json.Serialization;

namespace YmmpxLibV2;

/// <summary>Environment settings. Defaults preserve the existing writer and keep external information private.</summary>
public sealed record SharedSettings
{
    /// <summary>Include local resource files unless excluded.</summary>
    [JsonRequired] public bool IncludeResources { get; init; } = true;
    /// <summary>Retain LayoutXml and ToolStates in the project copy.</summary>
    [JsonRequired] public bool IncludeProjectUiSettings { get; init; } = true;
    /// <summary>Exact paths, absolute or relative to the project directory.</summary>
    [JsonRequired] public IReadOnlyList<string> ExcludedResources { get; init; } = [];
    /// <summary>File extensions including a leading dot, matched without regard to case.</summary>
    [JsonRequired] public IReadOnlyList<string> ExcludedExtensions { get; init; } = [];
    /// <summary>Explicit absolute local search roots. No drives are searched by default.</summary>
    [JsonRequired] public IReadOnlyList<string> SearchFolders { get; init; } = [];
    /// <summary>Also check the original path supplied by the caller during recovery.</summary>
    [JsonRequired] public bool CheckOriginalPath { get; init; }
    /// <summary>Allow consideration of individually selected public links. Does not itself export anything.</summary>
    [JsonRequired] public bool AllowSourceLinks { get; init; }

    /// <summary>Returns a validated operation copy. Non-null override lists replace entire lists.</summary>
    public SharedSettings Resolve(SharedSettingsOverrides? operation = null)
    {
        var result = this with
        {
            IncludeResources = operation?.IncludeResources ?? IncludeResources,
            IncludeProjectUiSettings = operation?.IncludeProjectUiSettings ?? IncludeProjectUiSettings,
            CheckOriginalPath = operation?.CheckOriginalPath ?? CheckOriginalPath,
            AllowSourceLinks = operation?.AllowSourceLinks ?? AllowSourceLinks,
            ExcludedResources = Copy(operation?.ExcludedResources ?? ExcludedResources),
            ExcludedExtensions = Copy(operation?.ExcludedExtensions ?? ExcludedExtensions),
            SearchFolders = Copy(operation?.SearchFolders ?? SearchFolders)
        };
        foreach (var path in result.SearchFolders)
        {
            if (!Path.IsPathFullyQualified(path))
                throw new ArgumentException("Search folders must be absolute.");
            var full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows()) PackagePathValidator.ValidateWindowsOutput(full);
        }
        foreach (var path in result.ExcludedResources)
        {
            if (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))
                throw new ArgumentException("Ambiguous exclusion path.");
            var full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows()) PackagePathValidator.ValidateWindowsOutput(full);
        }
        foreach (var extension in result.ExcludedExtensions)
            if (extension.Length < 2 || extension[0] != '.' ||
                extension[1..].Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
                throw new ArgumentException("Invalid exclusion extension.");
        return result;
    }

    private static string[] Copy(IReadOnlyList<string>? values)
    {
        var copy = values?.ToArray() ?? throw new ArgumentException("A settings list is missing.");
        if (copy.Any(v => string.IsNullOrWhiteSpace(v) || v.Any(char.IsControl) || v != v.Trim()))
            throw new ArgumentException("Invalid settings list entry.");
        return copy;
    }

    /// <summary>Searches without writing to the source, project or catalog.</summary>
    public Task<ResourceRecoveryResult> FindCandidatesAsync(PackageManifestResource resource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var settings = Resolve();
        return ResourceRecoveryService.FindCandidatesAsync(settings.ForSearch(resource), settings.SearchFolders, cancellationToken);
    }

    internal PackageManifestResource ForSearch(PackageManifestResource resource) =>
        CheckOriginalPath || resource.OriginalPath is null ? resource : new PackageManifestResource(null, resource.FileName,
            resource.Length, resource.Sha256, resource.PackagePath, resource.Kind, resource.GroupId);
}

/// <summary>Per-operation choices. Null inherits the environment value.</summary>
public sealed record SharedSettingsOverrides(
    bool? IncludeResources = null,
    bool? IncludeProjectUiSettings = null,
    IReadOnlyList<string>? ExcludedResources = null,
    IReadOnlyList<string>? ExcludedExtensions = null,
    IReadOnlyList<string>? SearchFolders = null,
    bool? CheckOriginalPath = null,
    bool? AllowSourceLinks = null);
