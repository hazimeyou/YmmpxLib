using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using YmmpxLibV2;
using YmmpxLibV2.Plugin;
using YukkuriMovieMaker.Plugin;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--repair"])
        {
            IToolPlugin tool = new YmmpxLibV2Plugin();
            Check(tool.ViewType == typeof(RepairView) && tool.ViewModelType == typeof(RepairViewModel), "repair mode");
            Check(new RepairView().Content is TextBlock, "repair guidance");
            // Diagnostic only, emulate a host enumerating every plugin type.
            try { Check(typeof(YmmpxLibV2Plugin).Assembly.GetTypes().Length > 0, "type discovery"); }
            catch (System.Reflection.ReflectionTypeLoadException ex)
            {
                var loaded = ex.Types.OfType<Type>().Select(t => t.MetadataToken).ToHashSet();
                using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(typeof(YmmpxLibV2Plugin).Assembly.Location));
                var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                foreach (var t in md.TypeDefinitions.Where(t => !loaded.Contains(System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(t))))
                    Console.WriteLine(md.GetString(md.GetTypeDefinition(t).Name));
                return 1;
            }
            return 0;
        }
        var dispatcher = Dispatcher.CurrentDispatcher;
        var result = 1;
        dispatcher.InvokeAsync(async () =>
        {
            try { await RunAsync(); result = 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return result;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    private static async Task RunAsync()
    {
        Console.WriteLine($".NET {Environment.Version}");
        IToolPlugin plugin = new YmmpxLibV2Plugin();
        Check(plugin.ViewType == typeof(ManagementView) && plugin.ViewModelType == typeof(ManagementViewModel)
            && YmmpxRuntime.IsYmmBridgeAvailable, "tool + bridge");
        Check(YmmpxRuntime.GetYmmBridge() is IYmmDependencyProvider, "dependency capability");
        var provider = (IYmmDependencyProvider)YmmpxRuntime.GetYmmBridge()!;
        Check(provider.Files(new ProbeFile())?.Single() == "asset.png" &&
            provider.Files(new ProbeFile(true)) is null && provider.Files(new object()) is null,
            "IFileItem GetFiles, unsupported and failed owners");
        var root = Directory.CreateTempSubdirectory("Ymmpx-WPF-").FullName;
        Console.WriteLine(root);
        var directory = Path.Combine(root, "user", "plugin");
        Check(await OptionalConsumer.ReadAsync(directory) == "検索先 0 件、台帳 0 件", "Consumer store");
        var data = ManagementViewModel.DataPath(directory);
        var store = new SharedDataStore(data);
        bool confirm = false;
        var pages = new List<Uri>();
        var vm = new ManagementViewModel();
        bool available = true;
        var view = new ManagementView(() => available ? data : throw new InvalidOperationException(), _ => confirm, pages.Add)
            { DataContext = vm };
        await view.InitializeAsync();
        Check(view.CatalogPanel.IsEnabled && view.SettingsPanel.IsEnabled, "fresh environment");

        async Task Click(Button button)
        {
            Check(button.IsEnabled, button.Name + " enabled");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!view.IsEnabled) await Task.Delay(10, timeout.Token);
        }

        async Task Capture(int tab, string file)
        {
            view.Tabs.SelectedIndex = tab;
            var size = new Size(980, 780);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(root, file + ".png"));
            encoder.Save(output);
        }

        view.Tabs.SelectedIndex = 1;
        view.Folders.Text = "relative";
        await Click(view.SaveSettings);
        Check(view.Status.Text.Contains("絶対パス") && !File.Exists(Path.Combine(data, "settings.json")), "invalid settings");
        view.Folders.Text = @"C:\Demo\Materials" + Environment.NewLine + @"C:\Demo\Audio";
        view.Excluded.Text = @"work\preview.wav";
        view.Extensions.Text = ".tmp\r\n.bak";
        view.AllowLinks.IsChecked = true;
        view.IncludeUi.IsChecked = false;
        await Click(view.SaveSettings);
        view.IncludeFiles.IsChecked = false;
        view.Original.IsChecked = true;
        await Click(view.SaveSettings);
        var settings = await store.LoadSettingsAsync();
        Check(!settings.Value.IncludeResources && settings.Value.CheckOriginalPath && !settings.Value.IncludeProjectUiSettings &&
            settings.Value.SearchFolders.Count == 2 && settings.Value.AllowSourceLinks &&
            settings.Value.ExcludedExtensions.Count == 2 && settings.Value.ExcludedResources.Count == 1, "settings roundtrip");
        view.IncludeFiles.IsChecked = true;
        view.Original.IsChecked = false;
        await Click(view.SaveSettings);
        await Capture(1, "settings");

        view.Tabs.SelectedIndex = 0;
        var file = Path.Combine(root, "test.psd");
        File.WriteAllText(file, "synthetic-art");
        var names = new[] { "波音のループ", "潮風の案内人", "字幕レイアウト", "見出しゴシック" };
        for (var i = 0; i < 4; i++)
        {
            await Click(view.NewItem);
            view.ItemName.Text = names[i];
            view.Kind.SelectedIndex = i;
            view.Author.Text = i == 1 ? "凪サンプル" : "制作サンプル";
            view.Version.Text = "1.0";
            view.Url.Text = "https://example.org/sample/" + i;
            view.License.Text = "サンプル規約に従う";
            view.Rights.SelectedIndex = 1;
            if (i == 1)
            {
                view.Commons.Text = "nc12345";
                await view.HashAsync(file);
            }
            view.SourceChecked.IsChecked = true;
            view.MetadataChecked.IsChecked = true;
            await Click(view.SaveItem);
        }
        var catalog = await store.LoadCatalogAsync();
        Check(catalog.Value.Select(d => d.Kind).Distinct().Count() == 4 &&
            catalog.Value[1].Sha256 == (await ResourceIdentity.CreateAsync(file)).Sha256 &&
            catalog.Value[1].Length == 13 && view.Installed.Text.Contains("未確認"), "four kinds + file identity");
        view.Query.Text = "凪";
        Check(view.Entries.Items.Count == 1, "author search");
        view.Filter.SelectedIndex = 1;
        Check(view.Entries.Items.Count == 0, "type filter");
        view.Query.Text = "";
        view.Filter.SelectedIndex = 0;
        view.Entries.SelectedIndex = 1;
        Check(view.ItemName.Text == names[1] && view.SourceChecked.IsChecked == true, "select existing");
        var another = ManagementViewModel.DataPath(Path.Combine(root, "Other", "user", "plugin"));
        var other = new ManagementView(() => another, _ => false, pages.Add) { DataContext = vm };
        await other.InitializeAsync();
        Check(other.Entries.Items.Count == 0 && other.IncludeUi.IsChecked == true &&
            other.Storage.Text != view.Storage.Text, "isolated environments + shared host context");
        Check(pages.Count == 0, "no automatic launch");
        view.OpenSource(false);
        Check(pages.Count == 0, "declined URL");
        confirm = true;
        view.OpenSource(true);
        view.OpenSource(false);
        Check(pages.Count == 2 && pages[0].AbsoluteUri == "https://commons.nicovideo.jp/works/nc12345" &&
            pages[1].AbsoluteUri == "https://example.org/sample/1", "explicit targets (fake launcher)");
        view.Url.Text = "https://example.org/download?token=bad";
        view.OpenSource(false);
        Check(pages.Count == 2, "unsafe URL");
        view.Url.Text = "https://example.org/art";
        Check(!view.SourceChecked.IsEnabled && view.SourceChecked.IsChecked == false, "changed source reset");
        await Click(view.SaveItem);
        Check((await store.LoadCatalogAsync()).Value[1].SourceStatus == InformationStatus.Unverified, "persist reset");
        view.SourceChecked.IsChecked = true;
        await Click(view.SaveItem);
        await Capture(0, "catalog");
        await Capture(2, "data");
        Check(view.Workspace.ScrollableWidth == 0, "no horizontal overflow at capture size");
        view.Tabs.SelectedIndex = 0;
        confirm = false;
        await Click(view.DeleteItem);
        Check((await store.LoadCatalogAsync()).Value.Count == 4, "declined deletion");
        confirm = true;
        await Click(view.DeleteItem);
        Check((await store.LoadCatalogAsync()).Value.Count == 3 && File.Exists(file), "delete metadata only");
        var current = await store.LoadCatalogAsync();
        await store.SaveCatalogAsync(current);
        view.ItemName.Text = "競合";
        await Click(view.SaveItem);
        Check(view.Status.Text.Contains("他の操作") && (await store.LoadCatalogAsync()).Value.Count == 3, "stale edit rejected");
        var pluginPath = Path.Combine(directory, "YmmpxLibPlugin");
        var before = Directory.GetFiles(data).ToDictionary(p => p, File.ReadAllBytes);
        foreach (var dll in new[] { "YmmpxLibV2.dll", "YmmpxLibV2Plugin.dll" })
        {
            var dest = Path.Combine(pluginPath, dll);
            File.WriteAllText(dest, "old");
            File.Copy(Path.Combine(AppContext.BaseDirectory, dll), dest, true);
        }
        Check(before.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)), "DLL-only update preserves Data");
        var primary = Path.Combine(data, "settings.json");
        File.WriteAllText(primary, "broken");
        await Click(view.Reload);
        Check(!view.SettingsPanel.IsEnabled && view.CatalogPanel.IsEnabled && !view.RestoreSettings.IsEnabled &&
            view.SettingsState.Text.Contains("破損") && File.ReadAllText(primary) == "broken", "corruption not reset");
        File.Move(primary, primary + ".damaged");
        await Click(view.Reload);
        Check(view.RestoreSettings.IsEnabled, "verified backup ready");
        confirm = false;
        await Click(view.RestoreSettings);
        Check(!File.Exists(primary), "declined restore");
        confirm = true;
        available = false;
        await Click(view.Reload);
        Check(!view.RestoreSettings.IsEnabled && view.Storage.Text.Length == 0 &&
            !view.CatalogPanel.IsEnabled, "failed path lookup cannot reuse previous store");
        available = true;
        await Click(view.Reload);
        confirm = true;
        await Click(view.RestoreSettings);
        Check(File.ReadAllBytes(primary).SequenceEqual(File.ReadAllBytes(primary + ".bak")), "missing-only restore");
        await Click(view.Reload);
        Check(view.SettingsPanel.IsEnabled && view.Original.IsChecked == true, "restored settings loaded");
    }
}

internal sealed class ProbeFile(bool fail = false) : YukkuriMovieMaker.Project.IFileItem
{
    public IEnumerable<string> GetFiles() => fail ? throw new IOException() : ["asset.png"];
    public void ReplaceFile(string from, string to) => throw new InvalidOperationException();
    public IEnumerable<YukkuriMovieMaker.Project.TimelineResource> GetResources() => [];
}
