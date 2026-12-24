# R9　共同編集用の受け渡しと公開 SDK

対象は保存したプロジェクトの受け渡し。開いている Timeline を変更しない。
Core は net10.0 のまま、ホスト API と WPF を参照しない。
以下は .NET 10 以上、暗黙の using を有効にした第三者 Consumer で使用できる。

## 何を確認できるか

| 入力 | API | 証拠と限界 |
|---|---|---|
| 保存済み .ymmp | ProjectDependencies.Scan | 入れ子の FilePath、JSON Pointer、直近の所有オブジェクトの $type。未知プロパティや別名のパスは推定しない |
| 公開契約を持つオブジェクト | IYmmDependencyProvider.Files | IFileItem.GetFiles() が返した参照。非対応・列挙失敗は null。空配列も「依存なし」の保証にはならない |
| 立ち絵・図形 | 同上 | キャラクター、アイテム、表情、図形の各パラメーターを所有元から個別に渡す。具象型が IFileItem に対応する場合のみ列挙 |
| 映像・音声エフェクト | 同上 | 渡したインスタンスの公開契約のみ。基底実装が空の場合もある。子への再帰や ReplaceFile は行わない |
| プラグイン | Inspect の UserPlugins | 公開 PluginLoader.UserPlugins の表示名。読み込みに失敗した DLL や全インストール状態、プロジェクトでの使用は証明しない |
| フォント | FontNames と MatchedFonts | Font、FontName、FontFamily の文字列候補と Windows の WPF システムファミリー名・地域別名称を大文字小文字無視で照合。代替描画、字形、バージョン、埋め込み・独自フォントは未確認 |

型名文字列を実行・ロードしない。保存した JSON からの候補と SDK の実オブジェクトは別の情報源。
ホストから所有者を提供できない経路では保存データだけを使う。未保存の変更は含まない。
Bridge 未登録や照合不能は未確認。呼び出し側が SDK オブジェクトを扱える UI スレッドで照会する。

```csharp
using YmmpxLibV2;

static class TeamConsumer
{
    public static (ProjectDependencies Saved, HostDependencies? Host, IReadOnlyList<string>? Files)
        Inspect(string savedJson, object? sdkOwner)
    {
        var saved = ProjectDependencies.Scan(savedJson);
        var provider = YmmpxRuntime.GetYmmBridge() as IYmmDependencyProvider;
        return (saved, provider?.Inspect(saved.FontNames), provider?.Files(sdkOwner));
    }

    public static async Task SendAsync(SharedDataStore store, string project, string output,
        string originalReference, Guid selectedId, Func<SourcePreview, bool> approve, CancellationToken token)
    {
        var settings = (await store.LoadSettingsAsync(token)).Value;
        var catalog = await store.LoadCatalogAsync(token);
        var selected = catalog.Value.Single(d => d.Id == selectedId);
        var request = new YmmpxV2WriteRequest(project, output) { SourceCatalogRevision = catalog.Revision };
        await YmmpxV2Writer.WriteWithSourcesAsync(request, store, settings,
            [new SourceChoice(originalReference, SourceMode.LinkOnly, selected.Id,
                SourceProvider.AuthorSite, SourceFields.Identity)], approve, token);
    }

    public static async Task<ResourceRecoveryPlan> PrepareCopyAsync(PackageSources sources,
        LoadedYmmpxProject resolvedProject, string linkId, SharedSettings receiverSettings,
        Func<ResourceRecoverySearch, string[]> choose, CancellationToken token)
    {
        if (sources.Error is { } error) throw new InvalidDataException(error);
        var search = await sources.FindAsync(linkId, resolvedProject, receiverSettings, token);
        return ResourceRecoveryPlan.Create(resolvedProject, [search.Select(choose(search))], token);
    }
}
```

- 共通設定・台帳の取得は [R8](management-plugin.md) と同じ環境のストアを使う。上の送信例は
  入手先の出力許可があり、作者サイト・サイズ・SHA-256 が登録済みの素材を1件だけ渡す。
  残りは同梱されない。台帳選択時の revision を付けると、Writer が読む版の不一致を検出する。
  出力候補の本文、除外参照、公開情報、許諾を目視確認してから承認する。
- [R7](source-links.md) の Sources は読み込み時に保持する。同じセッションの本体参照を解決・展開した
  プロジェクトを渡し、[R6](resource-recovery-plan.md) の Changes を確認して SaveCopyAsync を呼ぶ。
  ハッシュ不明素材、Plugin、Font の自動適用は禁止。リンク先を開く場合は GetSourcePage の検証と明示確認を行う。
- Consumer の API 境界は通常参照。Core 自体がない状態での起動対策は
  [依存解決の検証](../investigations/v2-optional-consumer-r1.md) を参照。
  YMM4 内の DLL 探索、実プロジェクトの列挙や描画、フォント・ユーザープラグインの実機照合は未検証。
