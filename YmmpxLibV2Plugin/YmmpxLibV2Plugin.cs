using YukkuriMovieMaker.Plugin;

namespace YmmpxLibV2.Plugin;

/// <summary>
/// Registers the v2 YMM4 bridge when YMM4 loads this plugin.
/// </summary>
[PluginDetails(AuthorName = "hazimeyou", ContentId = "YmmpxLibV2")]
public sealed class YmmpxLibV2Plugin : IToolPlugin
{
    private static readonly Ymm4Bridge Bridge = new();

    public YmmpxLibV2Plugin()
    {
        YmmpxRuntime.RegisterYmmBridge(Bridge);
    }

    public string Name => "YMMPX v2 素材管理";
    public Type ViewModelType => typeof(ManagementViewModel);
    public Type ViewType => typeof(ManagementView);

    private sealed class Ymm4Bridge : IYmmBridge, IYmmDependencyProvider
    {
        public IReadOnlyList<string>? Files(object? owner) => DependencyProbe.Files(owner);
        public HostDependencies Inspect(IReadOnlyList<string> requestedFonts) => DependencyProbe.Inspect(requestedFonts);
    }
}
