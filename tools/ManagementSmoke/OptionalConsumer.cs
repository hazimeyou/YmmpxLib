using System.IO;
using System.Runtime.CompilerServices;
using YmmpxLibV2;
using YukkuriMovieMaker.Commons;

internal static class OptionalConsumer
{
    // Invoke from a tool command, not from plugin construction or registration.
    internal static async Task ShowCountsAsync(Action<string> show)
    {
        try { show(await ReadAsync(AppDirectories.PluginDirectory)); }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException
            or TypeLoadException or MissingMethodException or NotSupportedException)
        {
            show("統合版 YmmpxLibPlugin の導入と対応版を確認してください。");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            show(ex.Message);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async Task<string> ReadAsync(string pluginDirectory)
    {
        var store = Ymmpx.OpenStore(pluginDirectory);
        var settings = await store.LoadSettingsAsync();
        var catalog = await store.LoadCatalogAsync();
        return $"検索先 {settings.Value.SearchFolders.Count} 件、台帳 {catalog.Value.Count} 件";
    }
}
