# v2 Project Reference Resolution

## 目的と境界

v1 YMMPX は project 内の `FilePath` を package-relative path にし、links 定義で展開後の resource と対応付ける。v2 では次の順序で扱う。

```text
FormatDetector -> LegacyV1Reader -> LoadedYmmpxPackage
                                      |
                                      v
                 ProjectResourceReferenceMapper
                                      |
                                      v
                    YmmpxProjectReferenceResolver
                                      |
                                      v
                       YmmpxPackageExtractor -> disk
```

`LegacyV1Reader` は links 形式を解釈して `LegacyResourceLink` へ正規化する。`ProjectResourceReferenceMapper` はそこから形式非依存の `ProjectResourceReference` を作る。Resolver はその Mapping だけを受け取るため、`links.json`、`manifest.json`、`links.txt` の構文を知らない。

Extractor は project と resource を書き出すだけであり、LegacyV1 用の分岐を持たない。準備済みprojectは `YmmpxExtractionOptions.ProjectOverride` で明示的に渡す。元の `LoadedYmmpxProject` は変更しない。

## v1 互換規則

v1 production の展開処理と同じく、link 定義の優先順位は `links.json`、`manifest.json`、`links.txt` である。LegacyV1Reader がこの優先順位を適用し、Resolver に渡る時点では一つの Mapping になっている。

project JSON は再帰的に走査し、名前が `FilePath`（大小文字を区別しない）の**文字列値**を置換する。PSD の補助参照は後述の条件で同期する。区切り文字差を正規化し、Windowsでは大文字小文字を区別しない完全一致で対応付ける。filenameだけでは対応付けない。

- `FilePath: null`、非文字列値、未対応の FilePath は変更しない。
- 同じresourceを複数回参照していればすべて置換する。
- 同名でも OriginalReference / PackagePath が異なれば混同しない。
- linkだけがありprojectで参照されないresourceは通常どおり展開する。
- 同一OriginalReferenceが異なるPackagePathを指す曖昧Mappingは安全に失敗する。

## 出力pathとJSON保持

Resolverは共有の `PackageDestinationPathResolver` を使い、PackagePathからdestination root配下の絶対pathを計算する。path traversal、絶対path、drive/UNC path、destination外への出力は拒否する。Extractorも同じhelperを使う。

JSONは `JsonNode` で未知propertyを保持して更新する。JSONの整形・エスケープ表現は変わり得るが、意味的な変更は対応する `FilePath` と下記の PSD 補助参照に限定する。`$type`、`EnableLayers`、`EnableLayerPaths`、Character・Timeline等の既存状態を再構築しない。

## PSDとImageSequence

Writer と Resolver は v1.1.0 と同じ条件で PSD の補助参照を同期する。

- 同じ JSON オブジェクト内で最初の `FilePath` が PSD に変換され、`EnableLayers` または `EnableLayerPaths` がある場合に限る。キー名の大小文字は区別しない。先頭が未解決でも後続を主参照に繰り上げない。
- `EnableLayersFilePath` がなければ追加する。既存値は同じ変換処理で同じ出力パスに対応した場合だけ更新し、元のキー表記を維持する。別 PSD、未解決値、null は保持する。
- Writer は同梱先の相対パス、Resolver は展開先の絶対パスを設定する。補助参照の更新は `ReplacedReferenceCount` に加算しない。
- 旧パッケージに残った絶対パスがマッピングにない場合、ファイル名から同一性を推測しない。JSON の同期だけでは YMM4 の描画や Timeline 上の再認識は保証できない。

ImageSequenceは全frameをExtractorが出力し、ResolverはVideoItemの代表PNGの`FilePath`だけを展開先のsequence directoryへ向ける。projectへ他frameの参照を追加しない。

## 将来の利用

現行の YmmpxV2Reader は manifest から同じ `ProjectResourceReference` を作る。package内resourceがない場合のLocalResourceSearch/Recovery Candidateも、将来は同じMappingの解決元を差し替えて接続する。今回それらは実装しない。
