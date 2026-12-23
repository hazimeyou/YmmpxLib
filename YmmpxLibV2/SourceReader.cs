using System.IO.Compression;
using System.Text.Json;

namespace YmmpxLibV2;

internal static class SourceReader
{
    internal static async Task<PackageSources> ReadAsync(Dictionary<string, ZipArchiveEntry> entries,
        PackageManifest manifest, string project, CancellationToken token)
    {
        static bool Reserved(string path) => path.StartsWith("sources.", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !path.Contains('/');
        if (manifest.Resources.Any(r => Reserved(r.PackagePath)) ||
            manifest.Project is { } p && Reserved(p.PackagePath))
            throw new InvalidDataException("The source list cannot be a manifest entry.");
        var keys = entries.Keys.Where(Reserved).ToArray();
        if (keys.Length == 0) return PackageSources.Empty;
        if (keys.Length != 1 || keys[0] != SourceDocument.Entry)
            return new([], "Unsupported or conflicting source list version.");
        var entry = entries[keys[0]];
        try
        {
            if (entry.Length is < 1 or > SourceDocument.Limit)
                throw new InvalidDataException("Invalid source list size.");
            var bytes = new byte[(int)entry.Length];
            await using var stream = entry.Open();
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Unexpected extra source bytes.");
            var document = JsonSerializer.Deserialize<SourceDocument>(bytes, SourceDocument.Json)
                ?? throw new InvalidDataException("Empty source list.");
            var validated = document.Validate(project, manifest);
            foreach (var link in validated.Links)
                if (link.Targets.Count != 0 && SourceDocument.LinkedPaths(validated.Reference(link.Id), link).Any(entries.ContainsKey))
                    throw new InvalidDataException("Linked target also present in ZIP.");
            return validated;
        }
        catch (InvalidDataException ex) { return new([], ex.Message); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or IOException)
        {
            return new([], "Malformed source data or project mapping.");
        }
    }
}
