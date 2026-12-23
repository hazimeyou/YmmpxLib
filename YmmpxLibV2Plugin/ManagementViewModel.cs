using System.IO;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Plugin;

namespace YmmpxLibV2.Plugin;

/// <summary>One tool instance belongs to exactly one SDK plugin directory.</summary>
public sealed class ManagementViewModel
{
    public ManagementViewModel() { }

    internal static string DataPath(string pluginDirectory)
    {
        if (!Path.IsPathFullyQualified(pluginDirectory) || pluginDirectory.StartsWith(@"\\") ||
            pluginDirectory.StartsWith("//"))
            throw new InvalidOperationException("ローカルのプラグイン保存先を確認できません。");
        var root = new DirectoryInfo(pluginDirectory);
        if (!root.Name.Equals("plugin", StringComparison.OrdinalIgnoreCase) ||
            root.Parent?.Name.Equals("user", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidOperationException("この環境の user/plugin を確認できません。");
        return Path.Combine(root.FullName, "YmmpxLibV2Plugin", "Data");
    }

    internal static string CurrentPath() => DataPath(AppDirectories.PluginDirectory);
}

// The host can reuse a DataContext. Editing and revision state must remain per view.
internal sealed class ManagementSession
{
    internal SharedSnapshot<SharedSettings>? Settings { get; set; }
    internal SharedSnapshot<IReadOnlyList<DependencyInfo>>? Catalog { get; set; }
    internal DependencyInfo? Editing { get; set; }

    internal async Task UpdateAsync(SharedDataStore store, DependencyInfo? item)
    {
        var snapshot = Catalog ?? throw new InvalidOperationException();
        var list = snapshot.Value.ToList();
        if (Editing is null)
            list.Add(item ?? throw new InvalidOperationException());
        else
        {
            var index = list.FindIndex(d => d.Id == Editing.Id);
            if (index < 0) throw new SharedDataConflictException();
            if (item is null) list.RemoveAt(index);
            else list[index] = item;
        }
        Catalog = await store.SaveCatalogAsync(snapshot with { Value = list });
    }
}
