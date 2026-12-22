# v2 共通 Extraction 境界

## 目的

YMMPX の世代ごとに Extractor を増やさず、各 Reader が共通の
`LoadedYmmpxPackage` と Resource Content Access を提供し、
`YmmpxPackageExtractor` が project と resource を展開する構造にする。

```text
LegacyV1Reader / V2Reader / 将来の Reader
                 ↓
        YmmpxPackageSession
                 ↓
          LoadedYmmpxPackage
                 ↓
      YmmpxPackageExtractor
                 ↓
          destination directory
```

`LegacyV1Reader` だけが v1 の links、project marker、ZIP 内構造を解釈する。
展開処理は format 非依存なので、`LegacyV1Extractor` は作らない。
YmmpxV2Reader も同じ package model と content provider を返す。

## Reader と Session

Reader は archive を変更せず、project、resource metadata、link 情報を読み取る。
resource 本体を `byte[]` として package model に保持しない。

`LegacyV1Reader.OpenAsync` は `YmmpxPackageSession` を返す。session は
`IYmmpxResourceContentProvider` として `OpenResourceReadAsync` を提供し、
resource の ZIP entry を stream として開く。Reader 固有の `ZipArchive` や
`ZipArchiveEntry` は public model に露出しない。

- 入力 stream は呼び出し側所有であり、session を dispose しても閉じない。
- session は ZIP archive を所有する。返された resource stream を先に dispose し、
  その後 session を dispose する。
- session dispose 後の resource access は `ObjectDisposedException` で失敗する。
- 同一 session の同時 resource read は今回保証しない。Extractor は逐次的に読む。

従来の `LegacyV1Reader.ReadAsync` は metadata だけが必要な既存利用のため残し、
内部で session を閉じて `LoadedYmmpxPackage` を返す。

## Extractor

`YmmpxPackageExtractor.ExtractAsync` は `IYmmpxResourceContentProvider` を受け取り、
resource package path とprojectの安全な`OriginalFileName`に従って出力先へ書き出す。
project text は変更せず、resource はストリームから一定サイズずつ読み込む。
そのため動画、音声、PSD、連番 PNG を全量メモリへ読み込まない。

Extractor は Source Format を判定せず、`LegacyV1Reader` の concrete type にも依存しない。
Reader は format 固有の差を common model へ正規化してから渡す。

### 出力安全性

1. `PackagePathValidator` は ZIP のディレクトリエントリも検証する。絶対パス、ドライブ指定、
   空要素、ドット要素、Windows 予約名、禁止文字、末尾の空白・ピリオドを拒否する。
   区切りは従来どおりスラッシュに正規化する。展開前にプロジェクト名と全素材の出力先を検証し、
   名前の重複、ファイルとディレクトリの衝突、出力先や祖先の再解析ポイントを拒否する。
2. 既定の `FailIfExists` は既存ファイルを置換しない。明示した `Overwrite` でも開始後に
   新規作成・差し替えされた出力は拒否する。Reader に直接渡したパス付き FileStream の
   入力アーカイブも保護する。独自ストリームでは呼び出し側が入力と出力を分離する。
3. 全素材とプロジェクトをそれぞれ出力先と同じディレクトリの一時ファイルに書き込む。
   素材の実長を確認し、v2 Reader 由来の素材は manifest の SHA-256 と照合する。
   不一致は `ResourceWriteFailed` として公開前に停止する。v1 やハッシュのない独自プロバイダーでは
   長さのみを照合する。ハッシュは破損検出用で、manifest 自体の真正性は保証しない。
4. 公開直前までのキャンセルは `OperationCanceledException` で停止する。
   公開開始後はキャンセルで中断せず、素材を順に反映し、最後にプロジェクトを反映する。
   置換にはバックアップ付きの `File.Replace` を使う。失敗時には公開済み出力を逆順に戻す。
   一時ファイルの削除と復元ではファイル ID を再確認する。

全ファイルを同時に切り替えるトランザクションではない。強制終了、電源断、復元時のアクセス拒否では
一部の出力、空ディレクトリ、同じディレクトリ内の `.GUID.tmp` や `.GUID.bak` が残り得る。
復元できなかったバックアップは自動削除しない。復旧時は残存ファイルを保全し、内容を照合する。
確認から OS の移動処理までの競合や、同じファイル ID への外部からの直接編集を完全には防げない。
第三者が同時に書き換えられない専用の展開先を使う。

## 今回の境界

Extractor は package 内 content を安全に disk へ出す。LegacyV1 の links に基づく YMMP 内 `FilePath` 復元は、Extractorの外側にある `YmmpxProjectReferenceResolver` が行う。Resolverが作ったimmutable project copyを `YmmpxExtractionOptions.ProjectOverride` として明示的に渡せるため、Extractor自身はformat-specific linkを解釈しない。詳細は [Project Reference Resolution](project-reference-resolution.md) を参照する。

YMM4 型、Reflection、Plugin Portal、外部素材 Recovery はこの層へ持ち込まない。

## 関連文書

- [LegacyV1Reader](legacy-v1-reader.md)
- [Format Versioning](format-versioning.md)
