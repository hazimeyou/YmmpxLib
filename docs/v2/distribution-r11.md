# YMMPX 2.0.0-rc.1 検証専用配布候補

公開・自動導入・既存環境への上書きは禁止。正式対応範囲は実機受入後に決定する。

| 対象 | 使用する候補 | コンパイルに使う SDK の出典 |
| --- | --- | --- |
| .NET 10 YMM4 検証 | net10/YmmpxLibPlugin.ymme | [4.54.0.0](https://github.com/manju-summoner/YukkuriMovieMaker4/releases/tag/v4.54.0.0) |
| .NET 11 YMM4 検証 | net11/YmmpxLibPlugin.ymme | [4.58.0.0 Lite](https://github.com/manju-summoner/YukkuriMovieMaker4/releases/tag/v4.58.0.0) |
| .NET 10 以上の独立アプリ | YmmpxLibV2-2.0.0-rc.1-net10.zip またはローカル nupkg | YMM4 への参照なし |

両方の YMME で v1 と v2 の Core は .NET 10。v1 Plugin も .NET 10。v2 Plugin のみ対象 SDK ごとに変わる。展開先は単一の `user/plugin/YmmpxLibPlugin`。v1 の README.md は v1 についてのみ有効。別階層の YMME を混用しない。Consumer 側でも同じ SDK 用の候補を選ぶ。

v1 入力は [v1.1.0](https://github.com/hazimeyou/YmmpxLib/releases/tag/v1.1.0) の MIT 版を固定。公開済みコミット `6cff832c4648f43708a7305935c6303b61319a9d`、Core の SHA-256 は `9D6E0A5F1A6FE096098CE77F2FD7A970A83A5C7F0476844E441F003AAA10FE23`。独立アプリで nupkg を使う場合は `dotnet add package YmmpxLibV2 --version 2.0.0-rc.1 --source <候補ディレクトリ>`。同梱 v1 と同じ DLL を別途コピーしない。YMM4 Consumer は両 Core を通常参照し、`Private=false` で配布物から外す。

## 再生成

クリーンな Windows 環境で PowerShell 7.4 以上と .NET SDK 11.0.101、.NET 10/11 Desktop Runtime を使う。オンライン準備は空の環境だけで行う。SDK と v1 の取得には GitHub を使用する。4.54.0.0 は YukkuriMovieMaker_v4.54.0.0.zip の通常版を使用する。同じ版や同じコミットの表示でも DLL が異なる場合があるため、ZIP と Plugin・Controls の各 SHA-256 を固定する。オフラインの場合は v1 公式 ZIP と ymme を inputs に置き、固定 SDK の DLL を libs/YMM4 と inputs/sdk11 に用意する。NuGet 復元には依存パッケージも必要。

```powershell
./scripts/Prepare-CandidateInputs.ps1 -Assets ./inputs
./scripts/New-LibraryCandidate.ps1 -Assets ./inputs -Sdk11 ./inputs/sdk11 -Output ./candidate-2.0.0-rc.1
```

テストは Microsoft.Testing.Platform 2.5.3 と xUnit v3。リポジトリのルートで `dotnet test --solution YMMPXLib.slnx -c Release` を行う。

SHA256SUMS は出力ディレクトリ基準。Git の library-commit.txt は HEAD を記録するため、配布候補の照合時は未コミット差分のないチェックアウトを使用する。成果物の対象ファイルを列挙して組み立て、ZIP と nupkg のエントリー、内容を照合する。CI の v2 はブランチ検証用で、リリースや NuGet 公開権限を持たない。v1.* タグ用の別経路を v2 に流用しない。v1 更新時は公開版の由来・各入力ハッシュ・MIT 文書・両 Core の参照・旧 Consumer の非再ビルド試験を同時に見直す。

## 更新前

R10 の docs/v2/distribution-r10.md にあるバックアップ、旧配置退避、差分検査と手動移行の手順を適用する。Data/v2 と .bak は配布対象外。YMM4 の更新でディレクトリが置換される場合、退避と復元が必要。実機でのロード順や更新の受入が済むまで既存ユーザー環境では試験しない。
