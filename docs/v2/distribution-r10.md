# 統合配布の検証手順（R10、未公開）

## 構成

[公開済み v1.1.0](https://github.com/hazimeyou/YmmpxLib/releases/tag/v1.1.0) の配布名と ZIP 直下配置を維持する。統合版の候補名は同じ `YmmpxLibPlugin.ymme`。配布物を取り違えないように版とハッシュも確認する。既存のリリース用 workflow は v1 専用。統合版の正式配布や latest 経由の自動更新には使用しない。

```text
user/plugin/YmmpxLibPlugin/
  YmmpxLib.dll              v1 Core (.NET 10)
  YmmpxLibPlugin.dll        v1 IPlugin (.NET 10)
  YmmpxLibV2.dll            v2 Core (.NET 10)
  YmmpxLibV2Plugin.dll      v2 IToolPlugin (対象 SDK 別)
  YmmpxLib.deps.json
  YmmpxLibPlugin.deps.json
  LICENSE.txt
  README.md                 公開済み v1 の説明
  Data/v2/                  ローカル専用、配布対象外
```

v1 の IPlugin は既存の表示名を維持する。管理ツールと Bridge 登録は v2 のみ。各 Consumer のプラグインフォルダーへ Core を追加しない。独立プロセスの Unpacker は両方の Core を EXE 内に保持する。

公式 ymme の SHA-256 は `9D5EE82C96D6A5ED57D805306CFE037A6669F0D3D15D6C28919E1A59158680DA`。v1 の両 DLL はファイル版 1.1.0.0、製品版 `1.1.0+6cff832c4648f43708a7305935c6303b61319a9d`。

| ファイル | SHA-256 |
| --- | --- |
| YmmpxLib.dll | 9D6E0A5F1A6FE096098CE77F2FD7A970A83A5C7F0476844E441F003AAA10FE23 |
| YmmpxLibPlugin.dll | 8918C7B5141BFB27C62444B41C5899985D83CD250B06914F398AF78395D47CE7 |

## オフライン生成と模擬更新

PowerShell 7.4 以上を使用する。公式 ZIP の Core とライセンスを `libs/v1.1.0/` に固定し、ビルド時に SHA-256 を検査する。再照合用の公式 ZIP と配布生成用の ymme を手元に用意し、プロジェクト直下から実行する。SDK 参照を準備済みの環境での例。

```powershell
./scripts/Prepare-V1.ps1 ./inputs/YmmpxLib-v1.1.0.zip
dotnet build ./YmmpxLibV2Plugin -c Release
if ($LASTEXITCODE) { throw 'Build failed' }
$build = './YmmpxLibV2Plugin/bin/Release/net10.0-windows10.0.19041.0'
$v1 = './inputs/YmmpxLibPlugin.ymme'
$out = [IO.Directory]::CreateTempSubdirectory('ymmpx-package-')
./scripts/New-UnifiedPackage.ps1 $v1 $build $out.FullName
./scripts/Test-UnifiedPackage.ps1 $v1 $build
```

.NET 11 版は build に `-p:YmmpxSdk11=<隔離した SDK ディレクトリの絶対パス>` を追加し、出力の TFM を `net11.0-windows10.0.19041.0` に切り替える。SDK 別の候補は別の作業先に生成する。信頼済みの同一ビルドの DLL 一式を使う。スクリプトのファイル名・メジャー版検査は署名や API の一致を保証しない。

生成先は新規の専用ディレクトリとし、プラグイン検索範囲の外に置く。生成時の staging も残る。更新前は生成コマンドに `-CheckPluginRoot <隔離した user/plugin のコピー>` を指定する。全階層で同名 DLL の別配置、既存 DLL のバイト差異（新旧を問わない）、再解析ポイントを検出したら停止する。チェックは読み取り専用で、インストーラーを拘束しない。模擬試験では v1 だけの状態から生成し、旧・新の合成 Data を置いて ZIP を上書き展開し、再展開も含めて計 8 ファイルのハッシュを照合する。

## 更新・移行の境界

1. YMM4 と全 Consumer を停止する。環境ごとに既存フォルダー全体と旧 `user/plugin/YmmpxLibV2Plugin` を検索範囲外へバックアップし、ファイルごとにハッシュを照合する。作業はまず隔離コピーで行う。
2. v1.1.0 のみなら v1 のバイト列を維持して v2 を追加する。旧開発版の DLL は同時に読み込ませない。旧配置を退避した状態で検査する。別版があれば自動更新せず、互換性の再試験と組み直しを行う。
3. 旧 `YmmpxLibV2Plugin/Data` は自動移行しない。旧 Data が存在する間は `Ymmpx.OpenStore` が利用を拒否する。新 `YmmpxLibPlugin/Data/v2` が存在しない場合に限り、明示的な移行操作で旧 Data 全体（settings.json、dependencies.json と各 .bak を含む）を新しい場所へ複製する。コピー後に全ハッシュと SharedDataStore の読み出しを検証する。双方にデータがある場合や破損時は両者を保全し、手動で差分を確認する。上書き、初期化、複数環境の自動統合をしない。
4. 統合後に v1 単体 ymme を再適用しない。v1 の保守更新も 4 DLL 構成を再検証して配布する。実際の YMM4 更新でフォルダーが置換される場合は Data が失われ得る。更新後の DLL、Data、バックアップのハッシュと画面登録を確認する。相違があれば起動を保留し、差異を保全したうえで検証済みバックアップから復旧する。

実機での同一フォルダー内の複数 Plugin 検出、ロード順、フォルダー置換動作、外部の単体更新による降格防止は受入試験が必要。ZIP 模擬試験では保証しない。
