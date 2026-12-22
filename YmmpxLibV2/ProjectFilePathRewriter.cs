using System.Text.Json.Nodes;

namespace YmmpxLibV2;

internal static class ProjectFilePathRewriter
{
    internal static int Rewrite(JsonNode? node, Func<string, string?> convert, CancellationToken token,
        Action<JsonObject, string, string>? onFilePath = null)
    {
        token.ThrowIfCancellationRequested();
        var count = 0;
        if (node is JsonArray array)
        {
            foreach (var child in array)
                count += Rewrite(child, convert, token, onFilePath);
        }
        else if (node is JsonObject obj)
        {
            bool seenFilePath = false;
            string? primary = null;
            foreach (var property in obj.ToList())
            {
                if (property.Key.Equals("FilePath", StringComparison.OrdinalIgnoreCase))
                {
                    // v1.1.0 uses the first FilePath even if it is null or unmapped.
                    var first = !seenFilePath;
                    seenFilePath = true;
                    if (property.Value is JsonValue value && value.TryGetValue<string>(out var path) &&
                        !string.IsNullOrWhiteSpace(path) && convert(path) is { } destination)
                    {
                        onFilePath?.Invoke(obj, path, destination);
                        if (first) primary = destination;
                        obj[property.Key] = destination;
                        count++;
                        continue;
                    }
                }
                if (property.Value is JsonObject or JsonArray)
                    count += Rewrite(property.Value, convert, token, onFilePath);
            }

            if (primary is not null && Path.GetExtension(primary).Equals(".psd", StringComparison.OrdinalIgnoreCase))
                SynchronizeLayerPath(obj, primary, convert);
        }
        return count;
    }

    private static void SynchronizeLayerPath(JsonObject obj, string primary, Func<string, string?> convert)
    {
        if (!obj.Any(p => p.Key.Equals("EnableLayers", StringComparison.OrdinalIgnoreCase) ||
                          p.Key.Equals("EnableLayerPaths", StringComparison.OrdinalIgnoreCase)))
            return;

        var layer = obj.FirstOrDefault(p => p.Key.Equals("EnableLayersFilePath", StringComparison.OrdinalIgnoreCase));
        if (layer.Key is null)
            obj["EnableLayersFilePath"] = primary;
        else if (layer.Value is JsonValue value && value.TryGetValue<string>(out var path) &&
                 !string.IsNullOrWhiteSpace(path) && convert(path) is { } mapped &&
                 ProjectResourceReferenceMapper.GetPathComparer().Equals(primary, mapped))
            obj[layer.Key] = primary;
    }
}
