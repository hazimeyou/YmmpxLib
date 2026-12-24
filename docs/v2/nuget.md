# YmmpxLibV2 2.0.0-rc.1

ローカル検証用の .NET 10 Core。正式リリース前の候補です。
Format 2.0 で作成し、v1・v2 を判定して安全な新規出力へ展開します。

```csharp
using YmmpxLibV2;

static async Task<string> Restore(string archive, string destination)
{
    var result = await Ymmpx.ExtractAsync(archive, destination);
    if (result.NeedsReview)
        Console.WriteLine("未確認の参照または外部依存関係があります。");
    return result.ProjectFilePath;
}
```

作成は Ymmpx.PackAsync に専用 SharedDataStore、明示選択した SourceChoice の一覧と
SourcePreview の承認関数を渡してください。選んでいない本体は同梱されません。
本文に残る参照、公開リンク、再配布許諾は必ず確認してください。

独立プロセス向けに公式 v1.1.0 の YmmpxLib.dll を同梱しています。由来は
[公開版](https://github.com/hazimeyou/YmmpxLib/releases/tag/v1.1.0)
のコミット 6cff832c4648f43708a7305935c6303b61319a9d。MIT ライセンスは licenses/v1/LICENSE.txt に収録。
同名アセンブリの別版と混在させないでください。既存の v1 直接参照を併用する場合は同じバイト列を使用し、
出力が各 DLL 1 個であることを確認してください。YMM4 プラグインは統合版 YmmpxLibPlugin 内の DLL を
Copy Local 無効で通常参照してください。プラグインごとの複製は避けてください。
