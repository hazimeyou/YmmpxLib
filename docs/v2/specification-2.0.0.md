# YMMPX v2.0.0 完成仕様案

2026-12-25 R10。[統合 API](unified-api.md) と [統合配布](distribution-r10.md) を採用。R9 の[Consumer 連携](consumer-handoff.md) を追加。R5 の共通設定・素材台帳を再利用し、R4 `ab81fa2` の形式・PSD 互換処理と R3 のデータ保全を維持する。

**承認済みの製品方針**　YMMPX v2 は素材、外部依存関係、再リンクの共通管理基盤とする。
Core は YMM4 非依存。Plugin は公開 API を用いて環境単位の共通設定と素材管理を提供する。
Consumer は通常参照を優先し、Reflection と独自 DLL ロードの廃止を目指す。
欠損の検索・選択・再リンク、著作物の入手先リンク、v1.1.0 との互換性を製品範囲に含める。
R5 は Core 基盤と仕様の段階であり、全機能の出荷判定ではない。

## 必須機能と受入状況

| 領域 | 仕様案と受入条件 | 現状 |
|---|---|---|
| [形式](package-format.md) | ZIP に `_ymmpx.json`、`manifest.v2.json`、`project.ymmp`、必要な `resources/`、任意の `sources.v1.json`。ライブラリ 2.0.0、形式 2.0、manifest schema 1 を別管理。元のプロジェクト名を復元し、旧開発版は内部名へフォールバック | 実装・テスト済み |
| [互換性](compatibility.md) | 新規出力は 2.0。旧 v1 は `links.json` → `manifest.json` → `links.txt` の優先順で読み込む。未知の major/minor は展開せず、破損と識別対象外を区別。v1 Reader で v2 を読む保証はしない | 実装・テスト済み |
| [検出と同梱](v2-reader-writer.md) | JSON を再帰走査し、存在するローカルの FilePath を収集。画像・音声・動画・PSD・一般ファイルを扱い、同じパスは共用、同名別素材は連番で区別。VideoItem の番号付き PNG 群をまとめ、除外時はグループを分割しない。UI 設定の保持は既定で有効 | 実装・テスト済み。未解決・除外参照は元の値が残り得る |
| [復元](project-reference-resolution.md) | パッケージの対応表を使い、展開先を指すプロジェクトのコピーを作る。曖昧な対応を拒否し、ファイル名だけで推定しない。PSD は v1.1.0 相当の補助参照同期を行う | JSON とファイル展開は確認済み。実 PSD の描画・再保存は未検証 |
| [候補検索](resource-recovery.md) | 呼び出し側が渡す素材情報、明示ルート、指定済みの元パスを使う。長さで絞り SHA-256 で判定。改名可。0件・1件・複数件・部分失敗を報告。Plugin は対象外 | 読み取り専用 API と一括検索を実装済み |
| [共通管理](shared-management.md) | 環境ごとに同梱・除外・検索・プライバシー設定と依存先台帳を提供 | [R8 管理ツール](management-plugin.md) を実装。隔離 WPF 試験済み。実機での保存先・操作は未検証 |
| 再リンク | 利用者が候補を選択し、適用直前に再検証。元データを保全したコピーへ反映 | [Core 実装・合成試験済み](resource-recovery-plan.md)。Consumer の選択 UI を実装。実機未検証 |
| [入手先リンク](source-links.md) | 本体・リンクのみ・対象外の3方式。未同梱と展開済みを区別 | Core 出力・読込と R6 への接続を実装。Consumer の同梱・確認 UI を実装。導入状態の実機確認は未実施 |
| [データ保全](extraction-architecture.md) | 入力衝突・危険な ZIP パス・ジャンクションを拒否。既定は上書き禁止。全素材の検証後に公開し、プロジェクトは最後。置換失敗時は逆順に復元を試みる | R3 回帰テスト済み。下記の保証限界あり |
| [共存](coexistence.md) | v1 と別のアセンブリ名・名前空間・Plugin を使う。同時導入で旧 Consumer を維持し、未導入・非互換でも YMM4 の起動を妨げず案内する | 同時ビルドと識別子分離は確認済み。実機のロード順、案内、複数 Consumer は未検証 |

### 境界と保証

- 復元できるのは対応が確定した参照。Writer は通常 manifest に絶対パスを記録しないが、未解決・除外参照等がプロジェクト本文に残る場合がある。完全な匿名化は保証しない。
- 同梱素材が欠落した v2 ZIP は Reader が拒否する。検索 API は既知の `PackageManifestResource` を受け取る。未同梱でハッシュがない素材の特定、破損 ZIP の自動救済、検索結果の自動反映は行わない。
- v2 素材は作成時と展開時に長さ・SHA-256 を確認する。Open のみでは本文を照合しない。ハッシュのない v1 素材は長さのみ。署名や配布元の真正性は保証しない。
- 公開直前までキャンセルを受け付ける。公開中の電源断・強制終了、復元失敗、外部の同時変更には完全な原子性を保証しない。残った一時ファイルやバックアップは復旧前に保全する。

## 公開 API と依存関係

基本操作は `Ymmpx.PackAsync`、`DetectAsync`、`InspectAsync`、`ExtractAsync`、`OpenStore` に集約する。以下は詳細操作用。

1. 作成は `YmmpxV2Writer.WriteAsync` と `YmmpxV2WriteOptions` を使う。
2. `YmmpxFormatDetector.DetectAsync` の結果に従い `LegacyV1Reader.OpenAsync` または `YmmpxV2Reader.OpenAsync` を選ぶ。入力ストリームの所有者は呼び出し側。セッションは素材読み取り後に破棄する。
3. `ProjectResourceReferenceMapper.FromPackage` → `YmmpxProjectReferenceResolver.Resolve` → `YmmpxPackageExtractor.ExtractAsync` の順に使い、解決済みコピーを `ProjectOverride` で渡す。
4. [共通設定と台帳](shared-management.md)は環境別の絶対パスで `SharedDataStore` を生成する。読み込んだ設定は `CreateWriteOptions` と `SharedSettings.FindCandidatesAsync` から明示適用する。
5. 独立した検索は `ResourceRecoveryService.FindCandidatesAsync` または `LocalResourceSearch.FindMatchesAsync` を使う。候補が1件でも自動採用しない。

Core は `YmmpxLibV2`（net10.0）。YMM4 に依存せず、v1 の参照復元に公開版 YmmpxLib 1.1.0 を使う。`YmmpxLibV2Plugin`（既存 SDK は net10.0-windows10.0.19041.0、Lite 4.58 用は net11.0-windows10.0.19041.0）は Core と YMM4 SDK を参照し、`YmmpxRuntime` に `IYmmBridge` を登録する。Bridge に Timeline 操作 API はない。v1 の既存 API と DLL は維持し、v2 は独立した名前空間を使う。

[依存関係の検証](../investigations/v2-optional-consumer-r1.md)では、通常参照と NoInlining の呼び出し境界で欠損を捕捉できた。YMM4 内の兄弟フォルダー探索は未確認。既存 Consumer の独自解決を外す判断は実機確認後とする。[別プロセスの Unpacker](https://github.com/hazimeyou/YMMResourcePackager/commit/c7829c95f70e2be78289f05a442064e00c83b0a7) は Core を単一 EXE に同梱するため、外部 Core と別に更新が必要。

## 文書差分と承認候補

| 判断事項 | 根拠と推奨案 |
|---|---|
| v1 の保守範囲 | 旧共存文書は v1.0.1 を最終版としていたが、v1.1.0 タグが存在する。v1.1.0 との互換性維持は承認済み。保守終了時期は別途決める |
| PSD の受入基準 | 旧文書の FilePath 限定と v1.1.0 の同期規則に差があった。R4 で JSON の条件付き同期を実装。出荷前に実機で描画・再保存を確認し、[Timeline 操作](investigations/psd-timeline-relink-poc.md)は将来候補とする |
| 再リンクの範囲 | R4 の「検索まで」を更新し、明示選択後の再リンクも対象。自動選択・自動適用はしない |
| YMM4 の依存方式 | [Reflection 方針](reflection-boundary.md)は存在・互換性確認に限定。通常参照優先は承認済み。実機で解決できるまで現行方式を維持する。対象 YMM4 版と必須 Consumer を要決定 |
| 配布物 | [現行リリース処理](../../.github/workflows/release.yml)は v1 向け。両 Core と両 Plugin を同梱した `YmmpxLibPlugin.ymme` を生成する。v2 タグ作成前に v1 誤配布を防ぐ分岐が必要 |
| CLI・NuGet | `YMMPXCli` は v1 参照のサンプル。v2 CLI は未実装。NuGet は `YmmpxLibV2.2.0.0-dev` のローカル作成・別プロジェクトからの復元と呼び出しを確認。パッケージ README と公開工程は未整備。両者とも初版の必須配布から外す案 |

旧文書の「将来の Reader」と「未登録の Bridge」は実装状態に合わせて更新した。未決定事項は対応 YMM4 版、配布物・期限。R7 で配布経路、パッケージ形式、manifest schema は変更していない。

## 完成までの残作業と概算

1人の実作業時間。隔離環境が利用可能で、重大な設計変更がない前提。承認待ち、環境構築、実機で新たに見つかった障害の大規模改修は含めない。

| 順序 | 必須案の残作業 | 完了の証拠 | 人時 |
|---|---|---|---:|
| 1 | 対象版・公開 API・配布範囲の確定 | 承認済みの対象一覧と互換性表 | 2–4 |
| 2 | v2 専用の配布処理と CI の依存準備 | タグなしの試作 ZIP・ymme、内容・版・ハッシュ検査 | 5–9 |
| 3 | 隔離 YMM4 で未導入・導入・非互換、v1 共存、複数 Consumer を確認 | 起動ログ、案内表示、共有 DLL のロード記録 | 4–8 |
| 4 | PSD と代表素材の実プロジェクト互換試験 | 移動前後の表示、選択レイヤー、再保存・再読込の比較 | 3–6 |
| 5 | 回帰試験と導入・更新・復旧手順の確定 | クリーン環境での結果、既知制約、配布前レビュー | 3–5 |
| 8 | 管理ツールと Consumer 連携の実機受入、YMM4 公開 API の検証 | 別環境分離、設定反映、通常参照での動作記録 | 8–16 |
| | **R7 時点の小計（R8 後の再見積もり前）** | **本格 UI と環境構築を除く** | **25–48** |

R6 の見積もりから工程 7（リンク保存形式と Core の読み書き、8–16 人時）を除いた暫定値。工程番号は識別用で、最終試験は全実装後に行う。設定・台帳 UI は R8 で実装済み。候補選択 UI は R9 で実装。工程 8 は実機受入を残す。追加する場合は NuGet 公開準備 3–6 人時、v2 CLI 6–12 人時。複数プロジェクト、外部取得、Plugin 復旧、キャッシュ統合、次期形式は将来候補で、初版の見積もりに含めない。
