# 素材復元計画と再リンク（R6）

対象は呼び出し側が欠損と判断したプロジェクト参照。Core は元プロジェクトのスナップショット、
信頼できる素材の対応表、検索ルートを受け取り、ローカルの候補を検索する。
候補数に関係なく **選択・適用はそれぞれ明示操作** とする。YMM4 の型や UI に依存しない。

## 公開 API の使用例

以下の例は `using YmmpxLibV2;` と .NET 10 の暗黙の using を前提とする。
`selectedPath` は先に呼び出し側が選んだ候補の絶対パス。検索結果をそのまま自動採用しない。

```csharp
static async Task<ResourceRecoverySearch> SearchAsync(
    SharedDataStore store, Guid dependencyId, string missingReference, CancellationToken token)
{
    var settings = (await store.LoadSettingsAsync(token)).Value;
    var catalog = (await store.LoadCatalogAsync(token)).Value;
    var entry = catalog.Single(d => d.Id == dependencyId);
    return await ResourceRecoverySearch.FindAsync(settings, entry, missingReference, token);
}

static ResourceRecoveryPlan Preview(
    LoadedYmmpxProject project, ResourceRecoverySearch search, string selectedPath, CancellationToken token)
{
    var selection = search.Select(selectedPath);
    return ResourceRecoveryPlan.Create(project, [selection], token);
}
```

1. `search.Results[0].Candidates` と `Issues` を表示する。選択を取り消したら計画に加えない。
2. `plan.Changes` は元参照、候補の絶対パス、該当 FilePath の件数を示す。
   `plan.Preview` は PSD 補助参照も含む確認用コピー。検証の成功を示す結果ではない。
3. 確認後に `await plan.ApplyAsync(token)` で再検証済みの `YmmpxProjectResolutionResult` を取得する。
   ディスクへ直接保存する場合は `await plan.SaveCopyAsync(newPath, token)` を使う。
   どちらも呼び出すたびに全選択を再検証する。先に ApplyAsync を呼ぶ必要はない。

### 複数素材と外部依存先

```csharp
var searches = await ResourceRecoverySearch.FindBatchAsync(settings,
    [(portrait, "old/face.psd"), (voice, "old/voice.wav")], token);
var choices = new[] { searches[0].Select(chosenPsd), searches[1].Select(chosenWav) };
var batch = ResourceRecoveryPlan.Create(project, choices, token);
```

`portrait` と `voice` は R5 の `DependencyInfo`。R7 の[入手先一覧](source-links.md)からは PackageSources.FindAsync を使う。
プロジェクト上の対応とサイズ・SHA-256 を検証し、同じ選択・適用処理に接続する。台帳 ID は `DependencyId` に残り、
`catalog/<id>` は検索時の対応キーだけに使う。ZIP や manifest に架空の素材を追加しない。
Plugin・Font は対象外。ハッシュかサイズが不明なら検索前に拒否する。ハッシュのない旧 v1 素材も
別途信頼できる情報が必要であり、名前や入手先 URL からの推定では復元しない。

一括検索の結果は入力順。R5 の `SharedSettings.Resolve`、`SearchFolders`、`CheckOriginalPath` を適用する。
共通ルートは一度走査し、候補サイズに一致するファイルをハッシュで振り分ける。
有効な個別元パスがある場合は、別の素材にその場所を公開しないよう個別検索する。
検索結果の構成と部分失敗は[従来の候補検索](resource-recovery.md)を参照。

### manifest と連番

```csharp
var reference = new ProjectResourceReference("old/frame9.png", "resources/sequence_1/frame9.png");
var search = await ResourceRecoverySearch.FindAsync(settings, manifest, reference, token);
var choice = search.Select(chosen8, chosen9, chosen10);
var plan = ResourceRecoveryPlan.Create(project, [choice], token);
```

- `manifest` は `PackageManifest`。通常ファイルにも同じ入口を使える。対応付けるのは
  プロジェクト内の元の文字列と一意の PackagePath。両者の対応を指定する責任は呼び出し側にある。
- ImageSequence では代表フレームの GroupId を共有する全件が必須。番号付き PNG を数値順に並べ、
  `Results` と `RepresentativeIndex` を返す。上例では 8、9、10 の順で、代表は添字 1。
- 同じパッケージ内フォルダー、接頭辞、元ファイル名、連続番号、2枚以上が必要。
  先頭が 0 や 1 である必要はない。番号の重複・欠け、別種別の混在、不一致の代表名は拒否する。
  旧 Writer が保存できる意図的な飛び番も、R6 の復元では安全側に倒して拒否する。通常の読み書きは変更しない。
- 各フレームについて選んだパスを数値順に渡す。一つのディレクトリに元の名前で揃い、
  同系列の余分な PNG がないことを選択時と適用時に確認する。順序・内容・ファイル名の入れ替えは拒否する。
  代表 FilePath だけを対応するフレームに向け、存在しなかった参照を追加しない。
  番号付き PNG の VideoItem を通常素材として単体で置換することは許可しない。
- 完全性の基準は入力 manifest。元から記録されていない先頭・末尾の欠落は推定できない。

## 適用規則とデータ保全

- 空の計画、検索結果外のパス、同じ元参照への複数指定、対象 FilePath のない指定は拒否。
  区切りを正規化し、Windows では大文字小文字を区別しない。ファイル名だけで対応付けない。
  同一参照が複数箇所にあれば全件を反映する。オブジェクト単位の部分選択は行わない。
- 未選択参照と未知の JSON 値を意味的に保持する。空白やエスケープ表現は変わり得る。
  [PSD 参照同期](project-reference-resolution.md#psdとimagesequence)を共用し、別 PSD への補助参照を維持する。
  プロジェクトは計画作成時点のコピー。編集が続いた場合は新しいスナップショットから再計画する。
- 候補が1件でも明示選択を要求する。適用時はファイルを実際に開き、長さと全内容の SHA-256 を確認し、
  公開前にもファイル ID を照合する。内容が同一なら時刻だけの変更は拒否しない。
  Windows では書き込み・削除を共有しないハンドルを処理中保持するため、大量選択時は同時オープン数に注意する。
- 1件でも不一致、欠損、アクセス不能なら計画全体を停止。部分成功は返さない。
  対応の誤りは ArgumentException、内容や連番の不整合は InvalidDataException、削除・競合は
  IOException 系、権限は UnauthorizedAccessException、取消は OperationCanceledException を扱う。
- 保存先は既存ディレクトリ内の新規 `.ymmp` に限定する。未選択の相対参照の基準を保つため元と同じフォルダーを推奨。
  再解析ポイントを拒否し、同一フォルダーで一時ファイルをフラッシュして上書きなしで移動する。
  公開直前までキャンセル可能。既存出力の削除・上書き、素材ファイルのコピー・移動・配布は行わない。
- 強制終了時には一時ファイルが残り得る。確認と移動の間の競合、非協調プロセスによる変更、適用後の素材の存続、
  ハッシュ提供元の真正性、YMM4 の再生・描画は保証しない。既存形式の通常展開、壊れた ZIP の拒否、
  手動選択なしでの非適用、v1 製品コードの境界を維持する。

## 合成データによる一括復元計測

Windows、.NET 10 Release、各条件を別プロセスで3回実行した中央値（ミリ秒）。
単一検索フォルダー内に内容の異なるファイルを置き、試験コードから各1件の候補を明示指定した。
保存後にコピーを読み直し、全参照の一致を確認した時間は除く。

| 件数 | ファイルサイズ（バイト） | 検索・選択 | 計画作成 | 再検証・保存 |
|---:|---:|---:|---:|---:|
| 100 | 4096 | 55.6 | 6.1 | 65.2 |
| 500 | 4096 + 連続番号 | 134.4 | 7.4 | 256.7 |
| 1000 | 4096 | 224.1 | 7.7 | 473.5 |

実素材のサイズやストレージによって所要時間は変わる。保存完了まで全候補を開くため、同時に使うハンドル数も件数に比例する。
