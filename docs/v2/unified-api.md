# YMMPX v2 統合 API（R10 開発版）

## 最短の使い方

独立プロセスは .NET 10 以上を使用する。YmmpxLibV2 プロジェクトを通常参照するか、ローカル開発用パッケージを使う。両 Core が必要。YMM4 内での配置は[統合配布](distribution-r10.md)に従う。

```csharp
using YmmpxLibV2;

static async Task<string> ShareAsync(string project, string archive, string output,
    SharedDataStore store, SourceChoice[] selected, Func<SourcePreview, bool> confirm)
{
    await Ymmpx.PackAsync(project, archive, store, selected, confirm);
    var copy = await Ymmpx.ExtractAsync(archive, output);
    if (copy.Package.Sources.Error != null || copy.Unverified.Count != 0 ||
        copy.Package.Sources.Links.Count != 0)
        Console.WriteLine("外部依存関係と未確認参照を確認してください。");
    return copy.ProjectFilePath;
}
```

- [コンソール例](../../tools/UnifiedSample/Program.cs) は保存済みプロジェクトと明示指定した FilePath を使用する。確認画面に個人情報が含まれ得るため、出力を共有ログに転送しない。既存出力は置換しない。
- [YMM4 例](../../tools/ManagementSmoke/OptionalConsumer.cs) はツールから呼ぶ。SDK の PluginDirectory を OpenStore へ渡す。起動時の型やフィールドに任意依存を持たせず、NoInlining 境界外で欠損・非互換を案内する。データ破損と競合は別途処理し、初期化しない。公開 SDK の参照取得は [R9](consumer-handoff.md) を参照。
- [リンク出力と再リンク例](../../tools/UnifiedSample/LinkExample.cs) は実際に表示した台帳の revision を渡す。リンクと許諾は申告情報。URL は自動で開かない。検索結果から選んだ同一性確認可能なパスだけを Select へ渡す。連番は全フレームを順番どおり指定する。Changes を確認し、SaveCopyAsync で再検証して新規保存する。フォント・プラグインは情報表示まで。

```powershell
dotnet build tools/UnifiedSample -c Release
# data は専用のローカル保存先。voice.wav は JSON にある FilePath の値に合わせる。
dotnet run --project tools/UnifiedSample -c Release -- scene.ymmp sent.ymmpx data voice.wav
dotnet run --project tools/UnifiedSample -c Release -- sent.ymmpx restored
dotnet pack YmmpxLibV2 -c Release -o ./local-feed
```

独立プロセス用のローカル NuGet は YmmpxLibV2 2.0.0-dev に v1.1.0 の DLL とライセンスを含む。新規プロジェクトへは `dotnet add package YmmpxLibV2 --version 2.0.0-dev --source <ローカルフィード絶対パス>` で導入する。同名開発版のキャッシュを混用しない。YMM4 プラグインでは共有フォルダーを通常参照し、Copy Local をオフにする。独自 AssemblyResolve は不要な構成を目指す。兄弟フォルダーの探索は実機未確認。

## 責務と保証

| 操作 | API と責務 |
| --- | --- |
| 作成 | PackAsync は設定と台帳を読み、明示選択と最終プレビュー承認を要求する。出力は Format 2.0、manifest schema 1。未選択は同梱しない。本文に残る絶対パスや未知設定も確認する。公開 JSON は自動匿名化されない |
| 判定 | DetectAsync はヘッダー分類。InvalidArchive、InvalidDescriptor、NotYmmpx、未対応 major/minor を区別する。v2 の識別情報が壊れていても v1 に再試行しない |
| 読込 | InspectAsync はプロジェクトと Resources、Sources を返す。素材の全バイト照合や利用可能性の証明はしない |
| 展開 | ExtractAsync が入力を開いたまま判定、Reader 選択、参照検証、コピー作成、展開、破棄を管理する。Detection は選択経路、Package は原文、Resolution は復元後。形式拒否は YmmpxFormatException.Detection、本文の破損や出力衝突は各 Reader・Extractor の例外。キャンセルは OperationCanceledException |
| 依存関係 | Sources.Error、Sources.Links、Unverified は別々に確認する。Unverified は明示対応のない FilePath。リンク部の破損は既存 R7 の要確認扱い。壊れた本体をリンクへ降格しない |
| 保存先 | OpenStore は user/plugin から YmmpxLibPlugin/Data/v2 を選ぶ。旧 Data が残る場合は停止。独立アプリは明示した専用絶対パスで SharedDataStore を使える |

以前は Consumer が Detector、各 Reader、Mapper、Resolver、Extractor を順に呼んでいた。詳細 API はストリームや進捗、操作別設定、台帳の版管理のため維持する。新規コードでは基本操作を上表に集約する。

v1 は LegacyV1Reader で ZIP のパス、重複、上限とリンクを検証し、出力先対応を検証した JSON コピーだけを公開版 YmmpxProjectJson.ReplaceFilePaths に渡す。v1 の ExtractAndRestoreProject はファイル出力まで一体で行うため使用しない。v1 の同期処理中のキャンセルは復帰後に検査する。v2 は従来の Reader と書き換え処理を使う。共通 Extractor が入力衝突、再解析ポイント、長さ、v2 の SHA-256 を検査し、最後にプロジェクトを公開する。v1 には素材の暗号学的な整合性保証がない。

## 公開後の互換性基準案

公開面は Core の public 型、メンバー、列挙値、例外分類、既定値、ファイル形式と Plugin の公開契約。internal の検証手順、ZIP セッション内部、画面の状態、Consumer 内部の Features 呼び出しは第三者向け契約に含めない。Core は YMM4 を参照せず、v1 から v2 への参照もない。

2.0.0 確定時に DLL と代表パッケージを保存する。2.x で既存シグネチャ、列挙数値、データ互換を維持し、追加で既存のオーバーロード解決が変わらないか確認する。非推奨化と移行期間を経て破壊的変更はメジャー版で扱う。形式番号と各 schema はライブラリ版と独立に管理する。未知版は安全に拒否する。

[XML ドキュメント ID 一覧](api-doc-ids.txt) は Release ビルド後に scripts/Export-ApiDocIds.ps1 で再生成する。生成メンバー、戻り値、既定値を網羅するバイナリ互換性検査は別途必要。リリース前に旧 Consumer の再コンパイルなしでの試験、実機ロード順と更新、API 差分検査を行う。
