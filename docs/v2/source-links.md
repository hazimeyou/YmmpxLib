# 入手先リンク同梱仕様 1（R7）

**状態**　Core の Writer / Reader と R6 への接続を実装済み。
現行の YMMPX Format 2.0 と manifest schema 1 には変更を加えない。

## 1. 排他的な出力方式

一つの論理依存先につき、操作時に次のどれか一つを選ぶ。連番はグループ全体に適用する。
同じ依存先に相反する指定がある場合は書き出し前に利用者へ返し、勝手に本体同梱に切り替えない。

| 方式 | ZIP に含める内容 | 読み手の状態 |
|---|---|---|
| File（本体） | 実バイトと従来の manifest resource。入手先一覧には載せない | 展開と検証の成功後のみ「展開済み」 |
| LinkOnly（入手先のみ） | 選択した公開情報を任意の `sources.v1.json` に格納。本体・manifest resource・代替の空ファイルは作らない | 「本体未同梱・入手先あり」。利用可能・復元済みとは判定しない |
| Exclude（対象外） | 本体も入手先レコードも作らない | 除外。入手先情報の存在を推測しない |

共通設定の除外に一致した場合は Exclude を既定とする。LinkOnly は有効な
`AllowSourceLinks` と、対象ごとの明示選択の両方を必要とする。無効な URL やリンク未指定はエラー。
報告された許諾の種類やハッシュ一致で選択を自動変更しない。権利・規約の判断は利用者が行う。
Plugin やフォントのバイナリ同梱をこの仕様だけで有効化しない。

## 2. 入手先一覧

ZIP ルートに最大1個。LinkOnly が0件なら生成しない。UTF-8、schemaVersion 1、
最大 1 MiB、1～1,000 件。列挙値は表記どおりの文字列のみ。以下は形式例で、実在や許諾を表さない。

```json
{
  "schemaVersion": 1,
  "sources": [
    {
      "id": "asset-1",
      "mode": "LinkOnly",
      "kind": "CharacterArt",
      "name": "立ち絵サンプル",
      "provider": "NiconiCommons",
      "commonsId": "nc123",
      "sourceStatus": "Unverified",
      "targets": ["/Items/0/FilePath"]
    },
    {
      "id": "asset-2",
      "mode": "LinkOnly",
      "kind": "Font",
      "name": "書体サンプル",
      "provider": "FontPublisher",
      "url": "https://example.org/fonts/sample",
      "sourceStatus": "Unverified",
      "targets": []
    }
  ]
}
```

- 必須は例の共通キー。id はパッケージ内だけで一意の識別子とし、ローカル台帳の Guid を流用しない。
  kind は Material、CharacterArt、Plugin、Font。author、version、length、sha256、license、
  redistribution は利用者が選んだ情報だけを追加可能。欠損は未確認。照合に使う場合はサイズと SHA-256 の両方を必要とする。
- provider は GitHubRelease（リリース・ダウンロードページ）、NiconiCommons（作品ページ）、
  PluginPortal（詳細ページ）、FontPublisher（フォント公式配布元）、AuthorSite（作者のその他の配布ページ）。
  NiconiCommons は `nc` と数字の作品 ID を必須とし、作品 URL を併記する場合は同じ ID と確認できること。
  それ以外は HTTPS の公開ページ URL が必須。provider 名だけでは公式性・安全性を保証しない。
- sourceStatus は Unverified または UserChecked。利用者の確認申告は「作成者が確認」と区別し、
  受信環境で確認済みにはしない。未確認は未確認のまま。未知の列挙値は一覧を拒否する。URL 変更時の確認状態は R5 台帳の規則に従う。ライセンス表示も同様に出所を区別する。
- targets は同梱するプロジェクトの FilePath を指す JSON Pointer の配列。ファイル参照に紐づかない
  フォント・Plugin は空配列可。別の参照と競合する指定や、同梱済みの本体への指定は拒否する。
  任意プロパティの編集命令として解釈しない。補助参照は既存 PSD 規則による。
- 個別選択していない台帳項目、検索ルート、元の絶対パス、確認履歴、ユーザー名、秘密情報を一覧に出さない。
  ローカル設定・台帳全体をシリアライズして転用しない。プロジェクト本文に残る除外参照は別途事前表示し、
  機密パスが残る場合は確認なしに共有しない。

## 3. 読み込みと互換性

1. 既存の format 判定と manifest 検証を優先する。manifest にある素材が欠落・破損していたら停止する。
   リンク一覧があっても破損を LinkOnly に読み替えない。
2. 一覧は独立した任意情報として読む。重複 ID、重複キー、過大サイズ、不正な参照や URL、未知の版・種別では
   一覧の利用を停止し、理由を表示する。検証済みの本体とリンクの状態は別々に報告する。
3. 外部 URL は信頼しない。認証情報、ローカルパス、実行スキーム、秘密トークンを含むものは許可しない。
   外部ページは利用者の明示操作でのみ開く。読込・展開時の通信、自動取得、インストール、候補の自動適用は禁止。
4. 旧 v2 Reader は manifest 外の一覧を展開しない。旧版では「入手先あり」の案内はできない。
   v1 の `links.json` はパス変換用なので流用しない。旧 Reader での展開と新 Reader での未同梱表示を
   組み合わせた互換試験を実装前後に行う。
5. リンクの理解を読み込み必須にする場合や、旧 Reader で解釈できないプロジェクト表現が必要な場合は
   本仕様をそのまま適用しない。形式の版上げと旧版の安全停止を別途承認対象にする。

## 4. 互換性試験

3方式の混在、各 provider、未確認リンク、同名異素材、PSD・連番、台帳の非流出、古い Reader、
壊れた一覧、リンクと本体の競合、ハッシュ不一致、通信ゼロを確認する。受信後の検索・明示選択・
再検証・コピーへの適用は[再リンク工程](resource-recovery.md)とし、一覧を読んだだけでは実行しない。

R5 の互換性試験では現行 Writer の ZIP に試験用の一覧を手動追加し、現行 Reader で素材数とマッピング数が0件、Extractor の出力がプロジェクト1件のみになることを確認した。R7 の合成試験では、R6（6757ec9）のソースを別ビルドし、R7 で作成した3方式混在 ZIP からプロジェクトと File 指定の音声だけを展開できた。

## 5. R7 の公開 API

以下の例は `using YmmpxLibV2;` を前提とする。既存の `WriteAsync` の自動収集規則は変わらない。
入手先を扱う場合は必ず `WriteWithSourcesAsync` を使う。未指定の素材は Exclude であり、
共有設定で禁止したファイルの File 指定は拒否する。失敗時に通常 Writer へ切り替えない。

```csharp
static async Task ShareAsync(SharedDataStore store, Guid artId, Guid fontId,
    string project, string archive, Func<SourcePreview, bool> confirm, CancellationToken token)
{
    var settings = (await store.LoadSettingsAsync(token)).Value;
    // AllowSourceLinks が有効であること。参照は元の FilePath と同じ文字列を指定する。
    SourceChoice[] choices = [
        new("sound.wav", SourceMode.File),
        new("portrait.psd", SourceMode.LinkOnly, artId, SourceProvider.AuthorSite,
            SourceFields.Identity | SourceFields.Author),
        new(null, SourceMode.LinkOnly, fontId, SourceProvider.FontPublisher),
        new("private.png", SourceMode.Exclude)
    ];
    await YmmpxV2Writer.WriteWithSourcesAsync(new(project, archive), store, settings,
        choices, confirm, token);
}
```

- `request.Options` は指定しない。操作単位の上書きは `settings.Resolve(overrides)` を渡す。
  カタログの選択 ID は入力専用で、出力時にはランダムな新規 ID を作る。File・Exclude は台帳の指定を受け付けない。
- LinkOnly は名称・種類・配布元・作成者による確認状態を出す。作品 ID は NiconiCommons だけに出す。
  任意の Author、Version、License（再配布申告を含む）、Identity（サイズと SHA-256）は明示選択する。
  サイズまたは SHA-256 が欠けた状態で Identity を指定した場合、および手元の本体と台帳が一致しない場合は拒否する。
- リンク対象の FilePath を `external/{id}/{ファイル名}` に置換する。対応する ZIP エントリは存在しない。
  PSD 補助参照の同期は R4 と同じ。File の参照先は従来どおり resources 以下。
  Exclude は参照文字列を保持する。未選択の別表記が同梱先と競合する場合は中止する。
- confirm で最終 `ProjectJson`、`SourcesJson`、`IncludedFiles`（ZIP 内の本体パス）を必ず確認する。
  false は OperationCanceledException となり、ZIP は公開されない。プロジェクト名・素材名、除外参照、
  未知の設定、自由記述や URL 自体に含まれる個人情報まで自動判別はできない。無条件承認は避ける。
- URL は HTTPS の DNS ホストと限定した ASCII パスのみ。認証部、ポート、IP、localhost、
  クエリ、フラグメント、パーセント符号化、既知のトークン表記などは拒否する。
  GitHubRelease は github.com の所有者・リポジトリ以下の releases、NiconiCommons は nc と ASCII 数字、
  URL 併記時は `https://commons.nicovideo.jp/works/{作品ID}` に限定する。他の分類は送信者の申告。
  リンク先の到達性、真正性、権利、秘密文字列の完全な識別は保証しない。DNS 照会や HTTP 要求は行わない。

### 読み込みと再リンク

```csharp
static async Task<ResourceRecoveryPlan> PrepareAsync(LoadedYmmpxPackage package,
    SharedSettings settings, string selectedId, Func<ResourceRecoverySearch, string[]> choose,
    CancellationToken token)
{
    var sources = package.Sources;
    if (sources.Error is { } reason) throw new InvalidDataException(reason);
    var search = await sources.FindAsync(selectedId, package.Project, settings, token);
    var selection = search.Select(choose(search));
    return ResourceRecoveryPlan.Create(package.Project, [selection], token);
}
```

1. `YmmpxV2Reader.OpenAsync` の session.Package を使う。Resources は本体情報。
   Sources.Links は未同梱。Sources.Error があれば一覧全体を利用停止し、本体の展開結果とは別に扱う。
   一覧なしは Error が null かつ空配列。ZIP の重複エントリ、manifest の欠落・サイズ不一致は従来どおり読み込みを停止する。
   本体の SHA-256 は展開時に検証する。未知の sources.*.json は利用しない。
2. 一覧の ID を利用者が選ぶ。一般素材・立ち絵のうち Identity と ID に対応する外部参照を持つものだけ検索できる。
   同じパッケージ由来のプロジェクトを使う。元パス探索を無効化し、R5 の検索フォルダーだけを使う。
   対象と同じ FilePath は全出現箇所の JSON Pointer を要求する。受信時と検索時に照合し、
   検索から計画作成までに本文が変わった場合は検索をやり直す。ID やハッシュは電子署名ではない。
3. choose は各候補を表示し、明示選択された絶対パスを返す。キャンセルした場合は計画を作らない。
   複数対象では同じ本文に対する選択をまとめて Create へ渡す。Changes と Preview を確認し、
   `await plan.SaveCopyAsync(newProjectPath, token)` で新規コピーを保存する。
   同梱済みの相対参照を維持するため、通常展開したプロジェクトと同じディレクトリに保存する。
   Plugin・Font は情報表示専用。導入済みかどうか、受信者が確認済みかどうかは別管理とする。

### 連番

番号付き PNG の VideoItem は代表参照で一括指定する。File・LinkOnly は同じ接頭辞で連続する2枚以上が必要。
LinkOnly では Identity が必須。代表の length・sha256 に加えて、frames 配列に全フレームの
fileName・length・sha256 を数値順に記録する。代表が中間でも位置を保持する。
フォルダー内の系列を基準にするため、範囲の外側で既に失われた先頭・末尾は推定できない。
欠番・重複・順序違い・一部の同梱・別フォルダー混在を拒否し、
選択後の再検証には [R6 の復元計画](resource-recovery-plan.md) を用いる。
