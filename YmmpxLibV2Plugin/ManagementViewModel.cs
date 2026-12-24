using System.IO;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Plugin;

namespace YmmpxLibV2.Plugin;

/// <summary>One tool instance belongs to exactly one SDK plugin directory.</summary>
public sealed class ManagementViewModel
{
    public ManagementViewModel() { }

    internal static string DataPath(string pluginDirectory) => Ymmpx.OpenStore(pluginDirectory).DataDirectory;

    internal static string CurrentPath() => DataPath(AppDirectories.PluginDirectory);
}

// The host can reuse a DataContext. Editing and revision state must remain per view.
internal sealed class ManagementSession
{
    internal SharedSnapshot<SharedSettings>? Settings { get; set; }
    internal SharedSnapshot<IReadOnlyList<DependencyInfo>>? Catalog { get; set; }
    internal DependencyInfo? Editing { get; set; }

    // A concrete TaskAwaiter<CoreType> value field in an async state machine forces
    // the host to bind Core during type discovery, before the repair view can run.
    internal static async Task Receive<T>(Task<T> operation, Action<T> apply) => apply(await operation);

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
        await Receive(store.SaveCatalogAsync(snapshot with { Value = list }), saved => Catalog = saved);
    }
}
