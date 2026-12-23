# YMMPX v2 素材管理（R8）

YMM4 の公開 `IToolPlugin` に「YMMPX v2 素材管理」を登録する。既存の ContentId と
コンストラクターでの `YmmpxRuntime.RegisterYmmBridge` を維持する。ツールを開くまで設定や台帳は読まない。
WPF ビューは画面ごとに編集状態と読み込み時の revision を保持する。
既存の [R5 ストア](shared-management.md) が読み書き・検証・排他を担う。

## 画面の使い方

### 素材台帳

![隔離 WPF 試験での台帳画面](images/r8-catalog.png)

- 素材名・作者の部分一致と4種別を組み合わせて検索する。一般素材、立ち絵、プラグイン、フォントの登録・編集・削除に対応。
  フィルターは一覧だけに作用する。右側に編集中の項目が残る。削除は確認後に台帳だけから行う。
- ファイルを選ぶと `ResourceIdentity.CreateAsync` で SHA-256 とバイト数を取得する。選択パスや実体は保存しない。
  作者、バージョン、ライセンス、再配布の申告と確認状態は手動の記録。プラグイン・フォントの導入状況は未確認。
- URL とコモンズ作品 ID を区別する。変更時は入手先を未確認に戻して保存し、改めて確認する。
  「URL を開く」「作品を開く」は選択した一方のみを検証し、表示した URL に同意した場合だけ既定ブラウザーに渡す。
  素材の必須入力と URL の妥当性も検査する。自動参照、公式性・許諾の自動認定は行わない。
  ローカルに登録できても [R7 の公開 URL 条件](source-links.md) を満たさない URL は開けない。
- 競合時は自動で再保存しない。必要な編集内容を控え、再読み込みで最新状態と照合する。
  保存せずにツールを閉じると編集中の変更は失われる。

### 共通設定

![隔離 WPF 試験での設定画面](images/r8-settings.png)

本体と UI 設定の同梱、ファイルと拡張子の除外、検索フォルダー、元パス検索、入手先出力の許可を設定する。
保存後に Consumer が再読み込みすると反映される。ファイル除外はプロジェクト相対パスも可。
検索フォルダーは絶対パス、拡張子は先頭にピリオドを付け、各欄は1行に1件指定する。
リンク出力の許可だけで情報を共有することはない。

### データ管理と復旧

SDK の `AppDirectories.PluginDirectory` を起点とし、環境ごとの
`user/plugin/YmmpxLibV2Plugin/Data/` を表示する。ローカルの絶対パスで末尾が user/plugin の場合だけ受け付ける。
不明な場合は保存を止め、作業ディレクトリ・別環境に切り替えない。
設定は settings.json、台帳は dependencies.json。初回保存ではバックアップなし、更新時に直前の正常版を .bak に保持する。
検査では各文書とバックアップを同じロックの下で個別に検証する。

1. 更新や復旧の前に YMM4 と同じ保存先を使う全 Consumer を終了し、Data 全体をプラグイン外に退避する。
   更新パッケージには Data を入れず、DLL のみを差し替える。フォルダーごとの削除や初期化は避ける。
2. 本体が破損していても上書きしない。退避済みであること、バックアップの正常性を確認し、
   対象の壊れた本体だけを別の場所に移してからツールを起動する。
3. 本体なし・バックアップ正常の場合だけ復旧ボタンを利用できる。確認後、ロック内で revision と内容を再検証し、
   存在しない本体だけを復旧する。バックアップの中身を変えずにコピーする。復旧後は再読み込みする。
4. バックアップ自体が破損していれば自動修復しない。外部退避した正常な世代を別の場所で検証し、
   全 Consumer の停止中に復旧する。バックアップだけが破損した場合も退避してから対処する。
   設定と台帳は別々に保存するため、同時点の復元や電源断に対する完全な保全は保証しない。

## Consumer からの通常参照

Consumer は Core と公開 SDK を通常参照し、同一の保存先を明示する。ツールの画面クラスへの参照は不要。
以下は SDK からパスを得られる YMM4 内の例。別プロセスは呼び出し側から同じ環境の絶対パスを受け取る。

```csharp
using System.IO;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Plugin;
using YmmpxLibV2;

static class Example
{
    public static async Task<(YmmpxV2WriteOptions Options, IReadOnlyList<DependencyInfo> Items)>
        ReadAsync(CancellationToken token)
    {
        var path = AppDirectories.PluginDirectory;
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//"))
            throw new InvalidOperationException();
        var dir = new DirectoryInfo(path);
        if (!dir.Name.Equals("plugin", StringComparison.OrdinalIgnoreCase) ||
            dir.Parent?.Name.Equals("user", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidOperationException();
        var store = new SharedDataStore(Path.Combine(dir.FullName, "YmmpxLibV2Plugin", "Data"));
        var settings = await store.LoadSettingsAsync(token);
        var catalog = await store.LoadCatalogAsync(token);
        return (store.CreateWriteOptions(settings.Value), catalog.Value);
    }
}
```

通常の Writer には上記 Options を渡す。リンクを含める場合は [R7 の選択出力 API](source-links.md) に
store、設定、選択 ID と確認処理を渡す。設定変更時は元の snapshot の Value だけを差し替えて保存する。
Core の追加 API は `SharedDataStore.InspectAsync`、`RestoreMissingAsync`、
`DependencyInfo.GetSourcePage`。最後のメソッドは検証済み URI を返すだけで、通信しない。

## ビルドと検証の境界

| 対象 | 構成 |
|---|---|
| Core | net10.0、YMM4・WPF 非依存 |
| 既存 SDK 用 Plugin | net10.0-windows10.0.19041.0、libs/YMM4 の既存 .NET 10 SDK |
| YMM4 Lite 4.58.0.0 用 Plugin | net11.0-windows10.0.19041.0、公開 SDK を置いたディレクトリを YmmpxSdk11 で明示 |

SDK 11.0.101 で確認。4.58.0.0 は実行ファイルの版、runtimeconfig の net11.0 と
公開 YukkuriMovieMaker.Plugin.dll（SHA-256 `E4CFE084189DA33D0065EA123728C5A233BC281FEC21A4946E53043494ABC66C`）を照合。
既存の .NET 10 SDK の対応ホスト版は未特定。SDK は製品 Plugin 出力にコピーしない。
環境の自動検出や YMM4 への自動配置は行わない。

```powershell
dotnet test YMMPXLib.slnx -c Release
dotnet run --project tools/ManagementSmoke -c Release
dotnet build YmmpxLibV2Plugin -c Release "-p:YmmpxSdk11=$sdkCopy"
dotnet run --project tools/ManagementSmoke -c Release "-p:YmmpxSdk11=$sdkCopy"
```

`$sdkCopy` は .NET 11 用公開 DLL のコピーを置いた絶対ディレクトリ。両構成は順番にビルドする。
ManagementSmoke は STA で WPF を画面外描画し、一時ディレクトリに合成データと3画面の PNG を保存する。
上記画像は .NET 11 の隔離試験。実際のブラウザー起動は記録用の代替処理に置換し、ファイル選択後の処理を直接呼ぶ。
DLL の上書き模擬試験では Data 内の全ファイルが一致した。実際の ymme 更新挙動、YMM4 のツール一覧表示、
SDK が実環境で返すパス、テーマ、ダイアログ、実ブラウザー起動と複数 Consumer の実機受入は未検証。
