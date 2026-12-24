using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace YmmpxLibV2.Plugin;

public partial class ManagementView : UserControl
{
    private static readonly string[] Kinds = ["一般素材", "立ち絵", "プラグイン", "フォント"];
    private sealed record Row(DependencyInfo Entry)
    {
        public string Title => Entry.Name;
        public string Detail => $"{Kinds[(int)Entry.Kind]}  ·  {Entry.Author ?? "作者未登録"}";
    }

    private readonly Func<string> locate;
    private readonly Func<string, bool> confirm;
    private readonly Action<Uri> open;
    private readonly ManagementSession model = new();
    private SharedDataStore? store;
    private SharedDocumentHealth? settingsHealth, catalogHealth;
    private bool started, updating, editing;
    private long? length;

    public ManagementView() : this(ManagementViewModel.CurrentPath,
        message => MessageBox.Show(message, "YMMPX v2 素材管理", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes,
        page => Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose()) { }

    internal ManagementView(Func<string> locate, Func<string, bool> confirm, Action<Uri> open)
    {
        this.locate = locate;
        this.confirm = confirm;
        this.open = open;
        InitializeComponent();
        Kind.ItemsSource = Kinds;
        Filter.ItemsSource = new[] { "すべての種別" }.Concat(Kinds);
        Filter.SelectedIndex = 0;
        Rights.ItemsSource = new[] { "許諾未確認", "許可の記録あり", "禁止の記録あり" };
        foreach (var field in new[] { ItemName, Author, Version, Url, Commons, License })
            field.TextChanged += (_, _) => { if (!updating) editing = true; };
        foreach (var box in new[] { MetadataChecked, SourceChecked })
            box.Click += (_, _) => editing = true;
        Rights.SelectionChanged += (_, _) => { if (!updating) editing = true; };
        SettingsPanel.IsEnabled = CatalogPanel.IsEnabled = false;
        RestoreSettings.IsEnabled = RestoreCatalog.IsEnabled = false;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e) => await InitializeAsync();

    internal Task InitializeAsync()
    {
        if (started) return Task.CompletedTask;
        started = true;
        return RunAsync(LoadAsync);
    }

    private void Report(string message, bool error = false)
    {
        Status.Text = message;
        Status.Foreground = error ? Brushes.DarkRed : Brushes.DarkSlateGray;
    }

    private static string Explain(Exception ex) => ex switch
    {
        SharedDataConflictException => "他の操作で更新されました。入力を控えて再読み込みし、変更を照合してください。",
        InvalidDataException => "ファイルの破損または未対応の形式です。データ管理で状態と復旧手順を確認してください。",
        UnauthorizedAccessException => "アクセスできません。保存先と書き込み権限を確認してください。",
        IOException => "読み書きに失敗しました。空き容量、他のアプリによる使用、リンクを含むパスを確認してください。",
        ArgumentException or FormatException => "入力を確認してください。名称、HTTPS の URL、nc と数字の作品 ID、許諾の根拠が必要な項目があります。",
        _ => "操作を完了できませんでした。保存先と入力内容を確認してください。"
    };

    private async Task RunAsync(Func<Task> action)
    {
        if (!IsEnabled) return;
        IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { Report(Explain(ex), true); }
        finally { IsEnabled = true; }
    }

    private async void ReloadClick(object sender, RoutedEventArgs e)
    {
        if (confirm("設定と台帳の未保存の変更を破棄して再読み込みしますか？"))
            await RunAsync(LoadAsync);
    }

    private async Task LoadAsync()
    {
        SettingsPanel.IsEnabled = CatalogPanel.IsEnabled = false;
        store = null;
        RestoreSettings.IsEnabled = RestoreCatalog.IsEnabled = false;
        settingsHealth = catalogHealth = null;
        Storage.Text = "";
        SettingsState.Text = CatalogState.Text = "未確認";
        model.Settings = null;
        model.Catalog = null;
        Edit(null);
        Entries.ItemsSource = null;
        Count.Text = "未読込";
        Query.Clear();
        Filter.SelectedIndex = 0;
        IncludeFiles.IsChecked = IncludeUi.IsChecked = AllowLinks.IsChecked = Original.IsChecked = false;
        Folders.Clear();
        Excluded.Clear();
        Extensions.Clear();
        try
        {
            Storage.Text = locate();
            store = new SharedDataStore(Storage.Text);
        }
        catch (IOException ex)
        {
            Report(ex.Message, true);
            return;
        }
        catch (Exception)
        {
            Report("この環境の user/plugin を特定できません。保存先を確認して再読み込みしてください。", true);
            return;
        }
        var errors = new List<string>();
        try
        {
            await ManagementSession.Receive(store.LoadSettingsAsync(), value => model.Settings = value);
            var value = model.Settings!.Value;
            IncludeFiles.IsChecked = value.IncludeResources;
            IncludeUi.IsChecked = value.IncludeProjectUiSettings;
            AllowLinks.IsChecked = value.AllowSourceLinks;
            Original.IsChecked = value.CheckOriginalPath;
            Folders.Text = string.Join(Environment.NewLine, value.SearchFolders);
            Excluded.Text = string.Join(Environment.NewLine, value.ExcludedResources);
            Extensions.Text = string.Join(Environment.NewLine, value.ExcludedExtensions);
            SettingsPanel.IsEnabled = true;
        }
        catch (Exception ex) { errors.Add("共通設定　" + Explain(ex)); }
        try
        {
            await ManagementSession.Receive(store.LoadCatalogAsync(), value => model.Catalog = value);
            CatalogPanel.IsEnabled = true;
            Edit(model.Catalog!.Value.FirstOrDefault());
        }
        catch (Exception ex) { errors.Add("素材台帳　" + Explain(ex)); }
        await InspectAsync();
        if (errors.Count > 0) Report(string.Join(Environment.NewLine, errors), true);
        else if (settingsHealth?.Backup == SharedFileState.Invalid || catalogHealth?.Backup == SharedFileState.Invalid)
            Report("バックアップに問題があります。保存前にデータ管理を確認してください。", true);
        else Report("この環境の共通設定と素材台帳を読み込みました。");
    }

    private static string[] Lines(TextBox field) =>
        field.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private async void SaveSettingsClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var snapshot = model.Settings!;
        var value = snapshot.Value with
        {
            IncludeResources = IncludeFiles.IsChecked == true,
            IncludeProjectUiSettings = IncludeUi.IsChecked == true,
            AllowSourceLinks = AllowLinks.IsChecked == true,
            CheckOriginalPath = Original.IsChecked == true,
            ExcludedResources = Lines(Excluded),
            ExcludedExtensions = Lines(Extensions),
            SearchFolders = Lines(Folders)
        };
        try { value.Resolve(); }
        catch (ArgumentException)
        {
            Report("フォルダーは絶対パス、拡張子は . から始め、前後に空白を入れず1行に1件指定してください。", true);
            return;
        }
        await ManagementSession.Receive(store!.SaveSettingsAsync(snapshot with { Value = value }), saved => model.Settings = saved);
        await AfterWriteAsync("共通設定を保存しました。");
    });

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (model.Catalog is null || updating) return;
        updating = true;
        try
        {
            var text = Query.Text.Trim();
            var rows = model.Catalog.Value.Where(d =>
                (Filter.SelectedIndex <= 0 || (int)d.Kind == Filter.SelectedIndex - 1) &&
                (d.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    d.Author?.Contains(text, StringComparison.OrdinalIgnoreCase) == true))
                .Select(d => new Row(d)).ToArray();
            Entries.ItemsSource = rows;
            Entries.SelectedItem = rows.FirstOrDefault(r => r.Entry.Id == model.Editing?.Id);
            Count.Text = $"{rows.Length} / {model.Catalog.Value.Count} 件";
        }
        finally { updating = false; }
    }

    private void Edit(DependencyInfo? item)
    {
        updating = true;
        try
        {
            model.Editing = item;
            EditTitle.Text = item is null ? "新しい素材" : "素材の詳細";
            DeleteItem.IsEnabled = item is not null;
            ItemName.Text = item?.Name ?? "";
            Kind.SelectedIndex = (int)(item?.Kind ?? DependencyKind.Material);
            Author.Text = item?.Author ?? "";
            Version.Text = item?.Version ?? "";
            Url.Text = item?.SourceUrl ?? "";
            Commons.Text = item?.CommonsId ?? "";
            License.Text = item?.License ?? "";
            Rights.SelectedIndex = (int)(item?.Redistribution ?? RedistributionStatus.Unknown);
            MetadataChecked.IsChecked = item?.MetadataStatus == InformationStatus.UserChecked;
            SourceChecked.IsChecked = item?.SourceStatus == InformationStatus.UserChecked;
            SourceChecked.IsEnabled = true;
            ShowHash(item?.Length, item?.Sha256);
            editing = false;
        }
        finally { updating = false; }
        FilterChanged(this, new RoutedEventArgs());
    }

    private bool CanDiscard() => !editing || confirm("編集中の素材の変更を破棄しますか？");

    private void SelectEntry(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Entries.SelectedItem is not Row row) return;
        if (CanDiscard()) Edit(row.Entry);
        else FilterChanged(sender, e);
    }

    private void NewClick(object sender, RoutedEventArgs e)
    {
        if (CanDiscard()) { Edit(null); ItemName.Focus(); }
    }

    private void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) editing = true;
        Installed.Text = Kind.SelectedIndex is 2 or 3 ? "導入状況　未確認" : "";
    }

    private static string? Optional(TextBox box) => box.Text.Length == 0 ? null : box.Text;

    private void SourceChanged(object sender, TextChangedEventArgs e)
    {
        if (updating) return;
        var previous = model.Editing;
        var changed = previous is not null &&
            (previous.SourceUrl != Optional(Url) || previous.CommonsId != Optional(Commons));
        SourceChecked.IsChecked = false;
        SourceChecked.IsEnabled = !changed;
        if (changed) Report("入手先を変更したため未確認で保存します。保存後に再確認してください。");
    }

    private DependencyInfo Current() => new(model.Editing?.Id ?? Guid.NewGuid(), ItemName.Text,
        (DependencyKind)Kind.SelectedIndex, Optional(Author), length, Optional(Digest), Optional(Version),
        Optional(Url), Optional(Commons), Optional(License), (RedistributionStatus)Rights.SelectedIndex,
        MetadataChecked.IsChecked == true ? InformationStatus.UserChecked : InformationStatus.Unverified,
        SourceChecked.IsChecked == true ? InformationStatus.UserChecked : InformationStatus.Unverified);

    private async void SaveItemClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var item = Current();
        if (string.IsNullOrWhiteSpace(item.Name)) { Report("素材名を入力してください。", true); return; }
        await model.UpdateAsync(store!, item);
        Edit(item);
        await AfterWriteAsync("台帳に保存しました。");
    });

    private async void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (model.Editing is not { } item || !confirm($"「{item.Name}」を台帳から削除しますか？\n素材ファイルは削除されません。")) return;
        await RunAsync(async () =>
        {
            await model.UpdateAsync(store!, null);
            Edit(null);
            await AfterWriteAsync("台帳から削除しました。");
        });
    }

    private void ShowHash(long? bytes, string? sha)
    {
        length = bytes;
        Digest.Text = sha ?? "";
        SizeLabel.Text = bytes is null ? "SHA-256" : $"SHA-256   {bytes:N0} B";
    }

    internal Task HashAsync(string path) => RunAsync(async () =>
    {
        Report("ファイルを照合しています…");
        await ManagementSession.Receive(ResourceIdentity.CreateAsync(path), identity => ShowHash(identity.Length, identity.Sha256));
        MetadataChecked.IsChecked = false;
        editing = true;
        Report("サイズと SHA-256 を取得しました。ファイルのパスは台帳に保存しません。");
    });

    private void ClearHashClick(object sender, RoutedEventArgs e)
    {
        ShowHash(null, null);
        MetadataChecked.IsChecked = false;
        editing = true;
    }

    private async void HashClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "SHA-256 を取得するファイル" };
        if (picker.ShowDialog() == true) await HashAsync(picker.FileName);
    }

    private void FolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "検索フォルダーを追加" };
        if (picker.ShowDialog() == true) Append(Folders, picker.FolderName);
    }

    private void ExcludeClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "除外するファイル", Multiselect = true };
        if (picker.ShowDialog() == true) foreach (var file in picker.FileNames) Append(Excluded, file);
    }

    private static void Append(TextBox box, string path) =>
        box.Text = string.IsNullOrEmpty(box.Text) ? path : box.Text.TrimEnd('\r', '\n') + Environment.NewLine + path;

    private void PageClick(object sender, RoutedEventArgs e) => OpenSource(false);
    private void CommonsClick(object sender, RoutedEventArgs e) => OpenSource(true);

    internal void OpenSource(bool commons)
    {
        try
        {
            var page = Current().GetSourcePage(commons);
            if (confirm($"ブラウザーで次のページを開きますか？\n\n{page.AbsoluteUri}\n\n配布元の公式性は未検証です。"))
                open(page);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or InvalidOperationException or FormatException)
        {
            Report("素材名と入手先を確認してください。公開 HTTPS ページまたは nc と数字の作品 ID が必要です。", true);
        }
        catch (Exception) { Report("ブラウザーを起動できませんでした。", true); }
    }

    private static string Describe(SharedFileState state) => state switch
    {
        SharedFileState.Valid => "正常",
        SharedFileState.Missing => "なし",
        _ => "破損・未対応"
    };

    private async Task AfterWriteAsync(string result)
    {
        try { await InspectAsync(); }
        catch (Exception)
        {
            Report(result + " ファイル状態の再確認に失敗しました。データ管理で確認してください。", true);
            return;
        }
        Report(result);
    }

    private async Task InspectAsync()
    {
        RestoreSettings.IsEnabled = RestoreCatalog.IsEnabled = false;
        SettingsState.Text = CatalogState.Text = "確認できません";
        if (store is null) throw new InvalidOperationException();
        await ManagementSession.Receive(store.InspectAsync(SharedDocumentKind.Settings),
            health => settingsHealth = Display(health, "共通設定", SettingsState, RestoreSettings));
        await ManagementSession.Receive(store.InspectAsync(SharedDocumentKind.Catalog),
            health => catalogHealth = Display(health, "素材台帳", CatalogState, RestoreCatalog));

        static SharedDocumentHealth Display(SharedDocumentHealth health, string name, TextBlock label, Button restore)
        {
            label.Text = $"{name}　　本体　{Describe(health.Primary)}　　 バックアップ　{Describe(health.Backup)}";
            restore.IsEnabled = health.Primary == SharedFileState.Missing && health.BackupRevision.HasValue;
            return health;
        }
    }

    private async void InspectClick(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await InspectAsync();
        Report("ファイルの状態を確認しました。");
    });

    private async void RestoreSettingsClick(object sender, RoutedEventArgs e) =>
        await RestoreAsync(settings: true, settingsHealth);

    private async void RestoreCatalogClick(object sender, RoutedEventArgs e) =>
        await RestoreAsync(settings: false, catalogHealth);

    private async Task RestoreAsync(bool settings, SharedDocumentHealth? health)
    {
        var name = settings ? "共通設定" : "素材台帳";
        if (health?.BackupRevision is not Guid revision ||
            !confirm($"{name}を直前のバックアップから復旧しますか？\n既存ファイルは置き換えません。")) return;
        await RunAsync(async () =>
        {
            await store!.RestoreMissingAsync(settings ? SharedDocumentKind.Settings : SharedDocumentKind.Catalog, revision);
            await AfterWriteAsync("復旧しました。再読み込みで内容を確認してください。");
        });
    }
}
