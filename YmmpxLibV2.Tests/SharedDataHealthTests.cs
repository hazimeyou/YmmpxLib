using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class SharedDataHealthTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("YmmpxHealth-").FullName;
    private SharedDataStore Store => new(root);
    private string Primary => Path.Combine(root, "settings.json");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(root, true);

    private async Task<SharedSnapshot<SharedSettings>> Prepare()
    {
        var old = await Store.SaveSettingsAsync(new(Guid.Empty, new SharedSettings()), Token);
        await Store.SaveSettingsAsync(old with { Value = new SharedSettings { AllowSourceLinks = true } }, Token);
        return old;
    }

    [Fact]
    public async Task InspectionDoesNotCreateMissingDocuments()
    {
        foreach (var kind in Enum.GetValues<SharedDocumentKind>())
            Assert.Equal(new SharedDocumentHealth(SharedFileState.Missing, SharedFileState.Missing, null),
                await Store.InspectAsync(kind, Token));
        Assert.DoesNotContain(Directory.GetFiles(root, "*.json*"), p => !p.EndsWith(".lock"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreNeverReplacesPresentData(bool corrupt)
    {
        var previous = await Prepare();
        if (corrupt) File.WriteAllText(Primary, "broken");
        var original = File.ReadAllBytes(Primary);
        var health = await Store.InspectAsync(SharedDocumentKind.Settings, Token);
        Assert.Equal(corrupt ? SharedFileState.Invalid : SharedFileState.Valid, health.Primary);
        Assert.Equal(previous.Revision, health.BackupRevision);
        await Assert.ThrowsAsync<SharedDataConflictException>(() =>
            Store.RestoreMissingAsync(SharedDocumentKind.Settings, previous.Revision, Token));
        Assert.Equal(original, File.ReadAllBytes(Primary));
    }

    [Fact]
    public async Task InvalidBackupCannotInitializeMissingPrimary()
    {
        var old = await Prepare();
        File.Move(Primary, Primary + ".damaged");
        File.WriteAllText(Primary + ".bak", "{}");
        var health = await Store.InspectAsync(SharedDocumentKind.Settings, Token);
        Assert.Equal(SharedFileState.Invalid, health.Backup);
        Assert.Null(health.BackupRevision);
        await Assert.ThrowsAsync<SharedDataConflictException>(() =>
            Store.RestoreMissingAsync(SharedDocumentKind.Settings, old.Revision, Token));
        Assert.False(File.Exists(Primary));
        Assert.Equal("{}", File.ReadAllText(Primary + ".bak"));
    }

    [Fact]
    public async Task StaleReviewAndCancellationDoNotPublish()
    {
        var first = await Prepare();
        var newer = await Store.LoadSettingsAsync(Token);
        await Store.SaveSettingsAsync(newer, Token);
        File.Move(Primary, Primary + ".saved");
        await Assert.ThrowsAsync<SharedDataConflictException>(() =>
            Store.RestoreMissingAsync(SharedDocumentKind.Settings, first.Revision, Token));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Store.RestoreMissingAsync(SharedDocumentKind.Settings, newer.Revision, cancel.Token));
        Assert.False(File.Exists(Primary));
        await Store.RestoreMissingAsync(SharedDocumentKind.Settings, newer.Revision, Token);
        Assert.Equal(newer.Revision, (await Store.LoadSettingsAsync(Token)).Revision);
    }

    [Fact]
    public async Task OnlyOneConsumerCanRestoreTheCatalog()
    {
        var item = new DependencyInfo(Guid.NewGuid(), "素材", DependencyKind.Material);
        var old = await Store.SaveCatalogAsync(new(Guid.Empty, [item]), Token);
        await Store.SaveCatalogAsync(old with { Value = [] }, Token);
        var path = Path.Combine(root, "dependencies.json");
        File.Move(path, path + ".saved");
        var copy = File.ReadAllBytes(path + ".bak");
        async Task<bool> Attempt()
        {
            try { await Store.RestoreMissingAsync(SharedDocumentKind.Catalog, old.Revision, Token); return true; }
            catch (SharedDataConflictException) { return false; }
        }
        Assert.Single(await Task.WhenAll(Attempt(), Attempt()), value => value);
        Assert.Equal(item, Assert.Single((await Store.LoadCatalogAsync(Token)).Value));
        Assert.Equal(copy, File.ReadAllBytes(path + ".bak"));
        Assert.Equal(copy, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("file:///C:/temp/example")]
    [InlineData("https://site.example/path?token=hidden")]
    [InlineData("https://name:secret@site.example/path")]
    [InlineData("https://127.0.0.1/test")]
    [InlineData("https://site.example/%20")]
    [InlineData("https://site.example/token/value")]
    public void UnsafeLinksCannotBeOpened(string url)
    {
        var item = new DependencyInfo(Guid.NewGuid(), "Font", DependencyKind.Font, SourceUrl: url);
        Assert.NotNull(Record.Exception(() => item.GetSourcePage(false)));
    }

    [Fact]
    public void NoImplicitFallbackToOtherSource()
    {
        var item = new DependencyInfo(Guid.NewGuid(), "Font", DependencyKind.Font, CommonsId: "nc123");
        Assert.Throws<InvalidOperationException>(() => item.GetSourcePage(false));
        Assert.Equal("https://commons.nicovideo.jp/works/nc123", item.GetSourcePage(true).AbsoluteUri);
    }
}
