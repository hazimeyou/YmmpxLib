# v2 Core の公開契約と互換性検査

基準は [2.0.0-rc.1 の候補](api-contract-2.0.0-rc.1.txt)。正式版の公開や承認を意味しない。
公開 API の操作例は [統合 API](unified-api.md)、配布時の固定 DLL は [R11 配布構成](distribution-r11.md) を参照。

## 再現方法

リポジトリのルートで実行する。Release ビルドの DLL が検査対象となる。

```powershell
dotnet build YmmpxLibV2 -c Release
dotnet run --project tools/ApiContract -c Release -- check
```

CI は上記の照合だけを実行する。基準の変更を提案する場合に限り、
`dotnet run --project tools/ApiContract -c Release -- baseline` で候補を出力する。
レビュー前に Git 差分、欠落メンバー、追加オーバーロード、利用側への影響を確認する。
公開時の基準はタグに対応した DLL、代表パッケージ、ビルド済み Consumer とともに別途保存する。
公開後の更新では旧基準を固定し、追加分も追跡する。CI 失敗を消すための無審査の再生成を禁止する。

## 検査範囲

[検査ツール](../../tools/ApiContract) は標準の PEReader と System.Reflection.Metadata で
実 DLL の型参照を名前に展開する。プラグインや出荷 Core に検査ツールへの依存はない。

- アセンブリ名、AssemblyVersion、カルチャー、公開鍵、型の名前空間と入れ子、継承・実装関係を記録する。
- 外部から参照可能な型、public・protected・protected internal のメソッド、コンストラクター、プロパティ、イベント、フィールドを対象とする。アクセサー、レコードの合成メンバーも含む。XML ドキュメントの件数と集計方法が異なる。
- 可視性、静的・仮想・抽象などのフラグ、引数名と順序、型、戻り値、既定値、列挙定数、ジェネリック制約、修飾子を記録する。属性は型名・コンストラクター署名・引数のバイト列で照合する。ビルドごとに変動する FileVersion、InformationalVersion、非同期・列挙の状態機械を指す属性を除外する。引数の表示で `0:` は戻り値を表す。
- 新しい API の追加も検出する。コンパイラ更新や属性の出力差で失敗した場合は意図した変化か確認する。外部型の参照先は単純アセンブリ名で識別する。暗黙のオーバーロード解決、構造体の物理配置、実装動作全般、署名の信頼性、Plugin の SDK 互換性はこの比較だけでは保証できない。
- 負試験では実際に別 DLL をビルドし、AssemblyVersion、列挙値、属性、既定値、戻り値、可視性、プロパティ削除を検出できるか検査する。
- 旧 Consumer 試験は固定済み公式 v1.1.0 だけを参照して小型 Consumer をビルドする。別の一時ディレクトリにそのバイナリと検証対象の両 Core を置き、Consumer の SHA-256 不変を確認して再コンパイルせずに v1 作成・展開を行う。さらに v2 API で同じパッケージを展開する。合成データによる独立プロセス試験であり、市場にあるすべての Consumer や YMM4 のロード順を保証しない。

## 例外・結果の契約

例外は一般にメソッドの型情報から推定できないため、以下は `check` の動作試験でも固定する。
例外のメッセージ文字列は契約に含めない。

| 操作 | 期待する結果 |
| --- | --- |
| ZIP として解釈不能な入力の展開 | YmmpxFormatException、Detection.Status が InvalidArchive |
| 既存入力に対する判定の事前キャンセル | OperationCanceledException 系 |
| 作成プレビューの承認拒否 | OperationCanceledException 系、新規出力なし |
| 作成先に既存ファイル | IOException 系、既存内容を維持 |
| 古い設定リビジョンの保存 | SharedDataConflictException |

このほか Reader、Extractor、Writer の詳細な失敗条件は回帰テストで固定する。
未確認の依存関係や壊れたリンクの扱いについては Sources.Error、Sources.Links、Unverified を確認する。
展開が完了しても利用可能性や著作権許諾は確定しない。

## 2.x での変更方針案

- AssemblyVersion は 2.0.0.0 を維持し、パッケージ版と製品版は別に更新する。公開済み v1.1.0 の DLL には v2 の版を付けない。
- 既定値、列挙値、型、名前空間、例外分類を維持する。新しい引数は既存メソッドを書き換えず、既存呼び出しが曖昧にならない追加 API として検討する。廃止予定 API は代替、移行例、警告期間を示し、削除や互換性のない変更は次のメジャー版に限定する。
- 形式 2.0、manifest schema 1、sources schema 1 を独立管理する。未知の形式や未対応の必須 manifest は拒否する。未知・破損の任意 sources は要確認として通知し、素材の取得成功とみなさない。
- 設定と台帳の schema はパッケージ形式から独立させる。将来の移行では元データとバックアップを保全し、新しい保存先への明示的なコピーと再検証を行う。未知版、競合、破損時には初期化・上書きしない。
