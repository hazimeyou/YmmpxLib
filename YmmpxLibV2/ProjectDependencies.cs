namespace YmmpxLibV2;

/// <summary>Saved FilePath location, exact original spelling, and serialized owner type when present.</summary>
public sealed record ProjectFileUse(string Pointer, string Reference, string? OwnerType);

/// <summary>Saved project evidence only. Type and font strings are hints, never proof of installation or usage.</summary>
public sealed record ProjectDependencies(IReadOnlyList<ProjectFileUse> Files, IReadOnlyList<string> FontNames,
    IReadOnlyList<string> TypeHints)
{
    /// <summary>Reads the same nested FilePath fields as the source writer. Does not load types or access files.</summary>
    public static ProjectDependencies Scan(string projectJson)
    {
        var fonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hints = new HashSet<string>(StringComparer.Ordinal);
        var targets = SourceDocument.Paths(projectJson, (key, value) =>
        {
            if (key is "Font" or "FontFamily" or "FontName") fonts.Add(value);
            if (key == "$type" && value.Contains(',')) hints.Add(value);
        });
        return new(targets.Select(t => new ProjectFileUse(t.Pointer, t.Path, t.Owner)).ToArray(),
            fonts.ToArray(), hints.ToArray());
    }
}

/// <summary>Optional host capability. Null means enumeration failed or is unavailable.</summary>
public interface IYmmDependencyProvider
{
    /// <summary>Returns paths reported by an explicitly supplied SDK owner, or null if unsupported/unavailable.</summary>
    IReadOnlyList<string>? Files(object? owner);

    /// <summary>Queries user plugins and exact system font-family matches on the host UI thread.</summary>
    HostDependencies Inspect(IReadOnlyList<string> requestedFonts);
}

/// <summary>User-plugin names are separate from project type hints. Missing font matches are inconclusive.</summary>
public sealed record HostDependencies(IReadOnlyList<string>? UserPlugins, IReadOnlyList<string>? MatchedFonts);
