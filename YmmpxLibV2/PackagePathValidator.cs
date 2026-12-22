namespace YmmpxLibV2;

internal static class PackagePathValidator
{
    internal static string? ValidateEntry(string name)
    {
        var directory = name.EndsWith('/') || name.EndsWith('\\');
        var path = NormalizeRelativePath(directory ? name[..^1] : name, "entryPath");
        return directory ? null : path;
    }

    public static string NormalizeRelativePath(string path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        var normalized = path.Replace('\\', '/');
        foreach (var segment in normalized.Split('/'))
            ValidateSegment(segment, parameterName);
        return normalized;
    }

    internal static void ValidateWindowsOutput(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException("Device paths are not supported.", nameof(fullPath));

        var relative = fullPath[Path.GetPathRoot(fullPath)!.Length..];
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            ValidateSegment(segment, nameof(fullPath));
    }

    private static void ValidateSegment(string segment, string parameterName)
    {
        // The archive must also be safe when unpacked on Windows.
        var stem = segment.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ') ||
            segment.Any(c => c < ' ' || "<>:\"|?*".Contains(c)) ||
            stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(stem[3])))
            throw new ArgumentException("Unsafe package path component.", parameterName);
    }
}
