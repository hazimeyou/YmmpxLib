# v2 Reader / Writer

`YmmpxV2Writer` はsource projectのcopyだけを変更してFormat 2.0 ZIPを作る。resourceのSHA-256はstreamで計算し、ZIPへのコピーもstreamで行う。source projectとsource resourceは変更しない。source projectのファイル名はmanifestのProject Metadataへ`OriginalFileName`として記録するが、絶対pathは記録しない。ZIP内の論理pathは引き続き`project.ymmp`である。出力は同じディレクトリの一時ファイルを完成させてから移動する。公開後の Completed 通知で例外が発生した場合、完成したアーカイブは残る。

`YmmpxV2Reader` は`YmmpxFormatDetector`がSupportedV2と判定したpackageだけを開き、descriptor、manifest、project、resource metadataをcommon `LoadedYmmpxPackage` と`YmmpxPackageSession`へ変換する。resource本体は`byte[]`保持せず、sessionのstream accessで読む。入力streamの所有権は呼び出し側に残る。

Resolverは`ProjectResourceReference`を受けて `FilePath` を展開先に復元し、対象の PSD 補助参照を同期する。Extractorは準備済みprojectとresource streamsをdiskへ出力する。`LoadedYmmpxProject.PackagePath`は内部論理path、`OriginalFileName`は出力filenameであり、Resolverは後者を保持する。v1/v2とも同じResolver／Extractorを使い、format分岐を持ち込まない。metadataなしの旧v2 packageでは`project.ymmp`を出力名に使う。

## 入力保護と整合性（R3）

- Format 2.0、manifest schema 1 と公開メソッドの引数は維持する。
- v1 安全対策ブランチの `aa13566` からファイル識別処理を v2 に移植した。
  `Overwrite=true` でも、出力と元プロジェクト、`FilePath`、除外素材、PSD の
  `EnableLayersFilePath`、動画の PNG 連番との衝突を拒否する。代表画像が欠損していても
  同じ連番の既存フレームを保護する。連番一覧は保護と書き込みで共用する。
- 既存出力はパスに加えてファイル ID を照合し、ハードリンク経由の入力も保護する。
  開始時に存在しない出力へは上書きなしで移動する。既存出力は公開直前にも同一性を確認する。
  出力先のリンク・ジャンクションや識別不能な既存ファイルへの上書きは許可しない。
- Writer は素材を ZIP に転送しながら長さと SHA-256 を再計算する。事前計算した値と
  異なる場合や Finalizing 時のキャンセルでは、完成先を置換しない。
- Reader は Open 時にはメタデータと ZIP の長さを確認し、ハッシュ値を抽出用に保持する。
  生の読み出しストリームだけでは照合しない。共通 Extractor が展開時に照合する。
  詳しくは[展開の安全性](extraction-architecture.md#出力安全性)を参照。

### v1.1.0 の PSD 互換処理（R4）

v1.1.0 の `YmmpxProjectJson.ReplaceObjectFilePath` は、レイヤー情報があり、
変換する PSD と同一の参照なら `EnableLayersFilePath` を同期し、キー欠落時は補う。
別 PSD を指す既存値は維持する。v2 の R3 ではこの値を上書き防止に使う。
R4 で Writer と Resolver にも[同じ同期・補完条件](project-reference-resolution.md#psdとimagesequence)を適用した。

## Consumer Writer Options

`YmmpxV2WriteRequest.Options` はConsumerがWriter内部のresource discoveryやZIP操作を再実装せずに利用するためのAPIである。

- `ExcludedResources` はproject directory基準で絶対pathへ正規化して照合する。Windowsでは大小文字を区別しない。空値と存在しない指定は無視する。除外resourceはmanifestとZIPへ含めず、package projectの該当`FilePath`は元参照のまま残す。
- PNG ImageSequenceはatomicである。sequenceの任意frameが除外される場合、sequence全体をpackageへ含めない。brokenな一部frame packageを作らない。
- `IncludeProjectUiSettings` のdefaultは`true`で、v1と同じくrootの`LayoutXml`と`ToolStates`を含める。`false`ではpackage project copyからこの2 propertyだけを削除し、source projectは変更しない。
- `Progress` は`IProgress<YmmpxV2WriteProgress>`であり、stage・current・total・resource名を通知する。stageはresource discovery、project処理、hash、package/resource書込、finalize、completedである。CoreはUI文言やUI frameworkへ依存しない。callback例外は呼び出し側の例外として伝播する。

Cancellationは`CancellationToken`だけが担当し、progressは結果やcancelの代替ではない。これらのoptionsはFormat 2.0やmanifest schema 1を変更しない。
