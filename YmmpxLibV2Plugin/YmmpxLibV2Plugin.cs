using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using YukkuriMovieMaker.Plugin;

namespace YmmpxLibV2.Plugin;

/// <summary>Registers one bridge and supplies a repair view when Core binding fails.</summary>
[PluginDetails(AuthorName = "hazimeyou", ContentId = "YmmpxLibV2")]
public sealed class YmmpxLibV2Plugin : IToolPlugin
{
    public YmmpxLibV2Plugin()
    {
        try { (ViewType, ViewModelType) = Bind(); }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or TypeLoadException
            or TypeInitializationException or MissingMemberException or InvalidOperationException)
        {
            ViewType = typeof(RepairView);
            ViewModelType = typeof(RepairViewModel);
        }
    }

    public string Name => "YMMPX v2 素材管理";
    public Type ViewModelType { get; }
    public Type ViewType { get; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Type, Type) Bind()
    {
        var plugin = typeof(YmmpxLibV2Plugin).Assembly.Location;
        var core = typeof(YmmpxRuntime).Assembly.Location;
        if (string.IsNullOrEmpty(plugin) || string.IsNullOrEmpty(core) ||
            System.Diagnostics.FileVersionInfo.GetVersionInfo(core).ProductVersion?.Split('+')[0] != "2.0.0-rc.1" ||
            !string.Equals(Path.GetDirectoryName(plugin), Path.GetDirectoryName(core), StringComparison.OrdinalIgnoreCase))
            throw new FileLoadException("Unexpected shared library location.");
        YmmpxRuntime.RegisterYmmBridge(Binding.Bridge);
        return (typeof(ManagementView), typeof(ManagementViewModel));
    }

    private static class Binding
    {
        internal static readonly DependencyBridge Bridge = new(DependencyProbe.Files, DependencyProbe.Inspect);
    }
}

/// <summary>Host-constructible fallback without optional dependency fields.</summary>
public sealed class RepairViewModel { }

/// <summary>Local repair guidance only. Never modifies or downloads files.</summary>
public sealed class RepairView : UserControl
{
    public RepairView() => Content = new TextBlock
    {
        Margin = new Thickness(16),
        TextWrapping = TextWrapping.Wrap,
        Text = "共有ライブラリを読み込めません。YMM4 を終了し、Data を保全してから統合版 YmmpxLibPlugin の DLL 一式と重複配置を確認してください。"
    };
}
