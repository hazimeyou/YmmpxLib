# YMMPX v2 任意依存の再検証（R1、2026-12-22）

対象は YmmpxLib f6ae325 と YMMResourcePackager bfcca4b。製品への採用は保留。
[前回調査](v2-optional-consumer-dependency.md) は YMM4 Lite 4.55.1.1 と旧ライブラリでの結果。

## 推奨する境界

YMM4 内では、ホストが共有 Core を解決できることを実機で確認した上で、
UI から Features.EntryPoint を通常参照する。起動時の型・初期化と外側の例外処理に
Core 型を出さず、操作時にだけ別メソッドを呼ぶ。前回はメソッドの JIT 時に依存解決が
失敗し、同じ本体の catch が実行されなかった。次の形なら呼出元で捕捉できた。

```csharp
[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static object? ReadBridge() => YmmpxLibV2.YmmpxRuntime.GetYmmBridge();
```

呼出元で try 内から ReadBridge() を呼ぶ。null は Bridge 未登録を表す。
FileNotFoundException の FileName で対象が YmmpxLibV2 か確認する。
ファイル欠損が確認できた場合は「YmmpxLibV2Plugin を導入し、再起動してください」、
配置済みならバージョンと読み込み状態の確認を案内する。TypeLoadException や
MissingMethodException も互換性確認の対象。実操作の await まで境界内に含める。
Bridge 取得だけでは全 API の互換性を保証できない。

現行の Features は Core を通常参照するが、ToolViewModel と別プロセスの Unpacker は
Features を動的に呼び、Shared の YmmpxLibV2RuntimeResolver が Core を事前ロードする。
別プロセスは YMM4 のロード済み DLL を共有できない。下記の兄弟配置で失敗したため、
両経路とも既存処理を維持する。別プロセスの配置・解決方法は別途検証が必要。

[公式の作成手順](https://manjubox.net/ymm4/faq/plugin/how_to_make/) と
Lite 4.58.0.0 の公開 SDK を確認。PluginDetailsAttribute の公開設定は AuthorName と
ContentId。別プラグインの依存宣言、版指定、ロード順を保証する手段は確認できなかった。

## Release 検証（SDK 11.0.101、YMM4 本体は未起動）

- .NET 11.0.1 の検証ホストで Lite 4.58 の IPlugin を実装した別 DLL 2 個を生成。
  Core は通常参照、Consumer は Private=false。ホスト側で v1 の AssemblyVersion を読み、
  本物の v2 Core にテスト用 Bridge を登録すると両者の取得結果は ReferenceEquals=true。
  未登録なら両者とも null。欠損時も両者の生成・Name 取得が成功し、操作時に案内文を返した。
  同名同版で GetYmmBridge を欠く模擬 DLL では両者が MissingMethodException を捕捉。
- .NET 10.0.16 の別の検証 EXE から実際の Features を通常参照。
  各条件でプロセスを分け、空の Items を持つ一時プロジェクトを RunPackAsync → RunUnpack
  で処理。EXE と同じ場所に Core がある場合は成功。欠損、user/plugin/YMMResourcePackager
  の隣の YmmpxLibV2Plugin にだけ配置、同名の模擬旧版 1.0.0.0 を同梱の各条件で
  FileNotFoundException。同版 2.0.0.0 で必要な型を欠く模擬 DLL は TypeLoadException。
  いずれも外側で捕捉。これらの検証に独自ロードや反射呼出は使用していない。
- dotnet test -c Release は Lib v2 125、v1 48、Packager 31 件成功、失敗・スキップ各 0。
  Lib のテストビルドには Lite 4.54.0.0 の Plugin SDK、Packager の YMM4_PATH には
  基準 Core を配置した一時ディレクトリを使用。

実機で残る確認は、隔離した Lite 4.58 での未導入起動・案内表示、別フォルダーからの
共有 Core 解決、v1/v2 同時導入、複数 Consumer と実際の Launcher での作成・展開。
通常の .NET ホストの探索結果から YMM4 のロード動作は判定できない。
