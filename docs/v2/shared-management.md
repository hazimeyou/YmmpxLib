# 環境別の共通管理（R5 実装仕様）

対象は `YmmpxLibV2`（net10.0）。設定・台帳の schema 1 は YMMPX の manifest schema とは別に管理する。
YMM4 のパス検出、設定画面、ネットワーク通信は行わない。

R8 の [共通管理ツールと Consumer 使用例](management-plugin.md) では、このストアを通常参照し、ファイル状態の検査と本体消失時の明示復旧を提供する。

## 保存先と責務

環境ごとに `Ymmpx.OpenStore(AppDirectories.PluginDirectory)` を呼ぶ。
保存先は `user/plugin/YmmpxLibPlugin/Data/v2/`。旧配置が残る場合は[移行](distribution-r10.md)を先に行う。複数の Consumer と別プロセスで
同じ環境を共有するには同じパスを渡す。別環境には別のパスを渡す。自動検出、環境間コピー、
旧設定の取り込みはしない。専用のローカルディレクトリを使い、アクセス権は呼び出し側で制限する。

| 方式 | 整合性・保守 | 採否 |
|---|---|---|
| 設定・台帳別の JSON | 標準の System.Text.Json、R3 のファイル識別を再利用。目視確認ができる。全件書き直し、文書間の一括更新なし | 採用。各文書は UTF-8 で最大 16 MiB |
| SQLite | トランザクション、部分更新、索引が有利。配布する依存 DLL、移行処理、ロック運用の検証が増える | 大規模化・高頻度更新時に再評価 |

`SharedDataStore` の生成だけでは書き込まない。初回アクセス時にディレクトリとロックファイルを作成する。
`settings.json` と `dependencies.json` は独立した文書。初回読込では各本体を作らず、既定値または
空リストと `Guid.Empty` を返す。診断は例外とリビジョンで返し、常設ログにユーザー情報を記録しない。

## 設定・優先順位

`SharedSettings` の既定値 → 環境に保存した値 → `SharedSettingsOverrides` の非 null 値の順に優先する。
`Resolve` は検証した別コピーを返す。空配列はその操作だけ全解除し、配列同士は結合しない。
操作の指定は暗黙に保存しない。共通保存先の保護・入力衝突検査は解除できない。

| プロパティ | 既定 | 適用範囲 |
|---|---|---|
| IncludeResources | true | false では素材ファイルを同梱せず、プロジェクトは保持 |
| IncludeProjectUiSettings | true | false ではコピーから LayoutXml、ToolStates を除く |
| ExcludedResources | 空 | プロジェクト基準の相対パスか絶対パスで除外。ワイルドカードではない |
| ExcludedExtensions | 空 | .wav 等、先頭ドットと英数字・ハイフン・下線。大小文字を区別しない |
| SearchFolders | 空 | 明示した絶対パスだけを検索ルートに使う。存在確認は検索時 |
| CheckOriginalPath | false | true の場合だけ元パスも検索に渡す。指定したルート内に元ファイルがあれば false でも検索対象 |
| AllowSourceLinks | false | R7 のリンク選択を許可する設定。true だけで書き出さない |

除外は両ルールの和集合。PNG 連番は従来のグループ単位で処理する。
`CreateWriteOptions` 経由では Data 配下のファイルと、作成開始時に直下にあるファイルの別名も除外し、
同領域を入力プロジェクトや出力 ZIP に指定すると拒否する。除外した参照文字列自体は残るため、
絶対パスを匿名化する機能ではない。既存の直接呼び出しには保存先や設定を暗黙に適用しない。

## 使用例

```csharp
var store = new SharedDataStore(dataDirectory);
var settings = await store.LoadSettingsAsync(token);
var updated = await store.SaveSettingsAsync(settings with
{
    Value = settings.Value with { SearchFolders = [assetDirectory] }
}, token);
var options = store.CreateWriteOptions(updated.Value, new(IncludeProjectUiSettings: false));
await YmmpxV2Writer.WriteAsync(new(projectPath, outputPath) { Options = options }, token);
var matches = await updated.Value.FindCandidatesAsync(resource, token);

var catalog = await store.LoadCatalogAsync(token);
var item = new DependencyInfo(Guid.NewGuid(), "立ち絵", DependencyKind.CharacterArt);
var saved = await store.SaveCatalogAsync(catalog with { Value = [..catalog.Value, item] }, token);
```

更新・削除は ID で選んだ要素を編集し、変更後のリスト全体を同じリビジョンで保存する。
別の書き手と競合したら再読込し、意図した編集だけを再適用する。古い全件リストの再送は避ける。

## 台帳と確認状態

`DependencyInfo` は空でない一意の Guid、名称、種別（Material、CharacterArt、Plugin、Font）が必須。
作者、サイズ、SHA-256、版、配布 URL、ニコニ・コモンズ ID、ライセンス・条件は欠損可能で、null は未確認。
サイズは非負、SHA-256 は16進64桁、URL は認証情報のない HTTPS、作品 ID は nc と数字。
構文検査だけで実在性や配布権を確認したことにはならない。

- `MetadataStatus` と `SourceStatus` は別々に Unverified が既定。UserChecked は入力者の申告であり、欠落項目は未確認のまま。
- 確認済みの入手先には URL または作品 ID が必要。同じ ID の URL または作品 ID を変更したら、
  未確認で保存してから再確認する。URL と作品 ID が両方あるときは組全体を確認対象とする。
- `Redistribution` は Unknown、ReportedAllowed、ReportedProhibited。後二者では条件・根拠の記入が必要。
  記録から同梱可能とは自動判定しない。Writer は台帳を自動照合しないため、利用者が出力対象を確認する。
- 全体はローカル専用。リンク出力の[仕様](source-links.md)で扱う情報は個別に選ぶ。

## 同時更新と復旧

1. 文書別の `.lock` を FileShare.None で開く。競合時は約20 msごとに最大約5秒待ち、キャンセル可能。
   プロセス終了時に OS がハンドルを解放する。残ったファイルの存在はロック保持を意味しない。
2. 排他中に `schemaVersion`、`revision`、`value`、`checksum` を検査する。チェックサムは
   revision の N 形式と value の生 JSON を連結した UTF-8 の SHA-256。改ざん防止署名ではない。
   壊れた JSON、重複キー、未知の項目・版、不正値、チェックサム不一致は InvalidDataException。
3. 保存要求の revision が異なる場合は SharedDataConflictException。入力不正は ArgumentException。
   新しい GUID を割り当て、シリアライズ結果を再検証する。
4. 同じディレクトリに固有名の一時ファイルを作り、ディスクへフラッシュしてから移動する。
   更新前の検証済みデータを先に `.bak` へ保存し、その後に本体を置換する。各1世代で、壊れたバックアップを上書きしない。
   キャンセルや失敗時は自分の一時ファイルのみ削除を試みる。書き込み中断後に残った他の一時ファイルは採用も削除もしない。
5. 本体破損時や本体消失でバックアップだけある場合は既定値で保存し直さない。利用を止めてディレクトリを保全し、
   別の一時ディレクトリでバックアップのコピーを本体名にして読み込み、内容確認後に復旧する。自動復旧は行わない。

想定は同じ規約を守るローカルプロセス。ネットワーク共有、第三者の直接編集、OS の電源断、
ファイル確認直後の差し替え、複数文書の同時コミットは保証外。平文保存のため認証トークンや秘密 URL は登録しない。

## R5 の検証記録（2026-12-23）

- Windows、SDK 11.0.101、.NET 10.0.16、隔離した一時ディレクトリを使用。Release / Debug で各 v1 48件、v2 191件が成功。追加26件は `SharedManagementTests` と `DataSafetyTests` に収録した。
- 別途、検証用 EXE を6プロセス同時に起動し、各10件を別 ID で台帳へ追加した。競合時は再読込して追加し直した。最終実装で2回とも7件の競合を検出し、各回60件の一意な記録を確認した。
- 各回、約10 MBのテスト項目を保存する子プロセスを本体用一時ファイルの作成中に停止した。再起動後は直前のリビジョン・60件の内容が一致し、追って保存できた。未完成の一時ファイルは各1件残った。電源断や置換命令の途中を検証した結果ではない。
- 実機 YMM4 とユーザーデータは対象外。R8 で管理 Plugin から接続済み。利用側は引き続き明示的に接続する。
