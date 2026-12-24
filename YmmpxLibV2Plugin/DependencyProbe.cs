using System.Windows.Media;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Project;

namespace YmmpxLibV2.Plugin;

/// <summary>Read-only examination of an owner explicitly supplied by a host consumer.</summary>
internal static class DependencyProbe
{
    /// <summary>Null means unsupported or failed. Empty means the owner returned no paths.
    /// Pass each material, character, shape or effect parameter separately on its owning thread.</summary>
    public static IReadOnlyList<string>? Files(object? owner)
    {
        if (owner is not IFileItem file) return null;
        try { return file.GetFiles().Where(path => !string.IsNullOrWhiteSpace(path)).ToArray(); }
        catch (Exception) { return null; }
    }

    internal static HostDependencies Inspect(IReadOnlyList<string> requestedFonts)
    {
        string[]? plugins = null, matches = null;
        try
        {
            plugins = PluginLoader.UserPlugins.Select(plugin => plugin.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        }
        catch (Exception) { /* The host may not have completed plugin discovery. */ }
        try
        {
            var fonts = Fonts.SystemFontFamilies.SelectMany(font => font.FamilyNames.Values.Append(font.Source))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            matches = requestedFonts.Where(fonts.Contains).ToArray();
        }
        catch (Exception) { /* Never report a failed query as a missing family. */ }
        return new(plugins, matches);
    }
}
