using System.IO.Compression;
using System.Text.Json;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class UnifiedTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("unified-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private string At(string name) => Path.Combine(root, name);
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundTripUsesExpectedRouteAndRestoresPsd(bool legacy)
    {
        var input = At("scene.ymmp");
        var archive = At("scene.ymmpx");
        var file = At("portrait.psd");
        File.WriteAllText(file, "synthetic");
        var json = JsonSerializer.Serialize(new { FilePath = file, EnableLayersFilePath = file, EnableLayers = new[] { 5 } });
        File.WriteAllText(input, json);
        if (legacy)
        {
            Assert.Equal(new Version(1, 1, 0, 0), YmmpxLib.YmmpxLibraryInfo.AssemblyVersion);
            await YmmpxLib.YmmpxPackageService.CreatePackageAsync(input, archive, cancellationToken: Token);
        }
        else
        {
            await Ymmpx.PackAsync(input, archive, new(At("private")), [new(file, SourceMode.File)],
                preview => preview.IncludedFiles.Count == 1 && preview.SourcesJson is null, Token);
        }
        var info = await Ymmpx.InspectAsync(archive, Token);
        Assert.Single(info.Resources);
        var result = await Ymmpx.ExtractAsync(archive, At("out"), Token);
        Assert.Equal(legacy ? YmmpxReaderRoute.LegacyV1 : YmmpxReaderRoute.V2, result.Detection.ReaderRoute);
        using var project = JsonDocument.Parse(File.ReadAllText(result.ProjectFilePath));
        var restored = project.RootElement.GetProperty("FilePath").GetString()!;
        Assert.Equal(restored, project.RootElement.GetProperty("EnableLayersFilePath").GetString());
        Assert.Equal("synthetic", File.ReadAllText(restored));
        Assert.NotEqual(file, restored);
        Assert.Equal(json, File.ReadAllText(input));
        await Assert.ThrowsAsync<YmmpxExtractionException>(() => Ymmpx.ExtractAsync(archive, At("out"), Token));
    }

    [Fact]
    public async Task OfflineCopyPreservesDocumentsBackupsAndRevisions()
    {
        var old = new SharedDataStore(At("backup/YmmpxLibV2Plugin/Data"));
        var first = await old.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        var latest = await old.SaveSettingsAsync(first with { Value = new() { IncludeResources = false } }, Token);
        var item = new DependencyInfo(Guid.NewGuid(), "item", DependencyKind.Material);
        var catalog = await old.SaveCatalogAsync(new(Guid.Empty, [item]), Token);
        var updated = await old.SaveCatalogAsync(catalog with { Value = [item with { Author = "author" }] }, Token);

        var store = Ymmpx.OpenStore(At("user/plugin"));
        var destination = Directory.CreateDirectory(store.DataDirectory);
        foreach (var name in new[] { "settings.json", "dependencies.json", "settings.json.bak", "dependencies.json.bak" })
        {
            var source = Path.Combine(old.DataDirectory, name);
            var target = Path.Combine(destination.FullName, name);
            File.Copy(source, target, false);
            Assert.Throws<IOException>(() => File.Copy(source, target, false));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(target));
        }
        Assert.Equal(latest.Revision, (await store.LoadSettingsAsync(Token)).Revision);
        Assert.Equal(updated.Revision, (await store.LoadCatalogAsync(Token)).Revision);
        Assert.Equal(first.Revision, (await store.InspectAsync(SharedDocumentKind.Settings, Token)).BackupRevision);
        Assert.Equal(catalog.Revision, (await store.InspectAsync(SharedDocumentKind.Catalog, Token)).BackupRevision);
    }

    [Fact]
    public void OldStoreRequiresExplicitMigrationEvenWhenBothExist()
    {
        var previous = Directory.CreateDirectory(At("user/plugin/YmmpxLibV2Plugin/Data"));
        var original = Path.Combine(previous.FullName, "settings.json");
        File.WriteAllText(original, "original");
        Assert.Throws<IOException>(() => Ymmpx.OpenStore(At("user/plugin")));
        Directory.CreateDirectory(At("user/plugin/YmmpxLibPlugin/Data/v2"));
        Assert.Throws<IOException>(() => Ymmpx.OpenStore(At("user/plugin")));
        Assert.Equal("original", File.ReadAllText(original));
    }

    [Fact]
    public async Task DeclineAndCollisionCannotWrite()
    {
        var input = At("scene.ymmp");
        File.WriteAllText(input, "{}");
        var store = Ymmpx.OpenStore(At("user/plugin"));
        Assert.Equal(Path.GetFullPath(At("user/plugin/YmmpxLibPlugin/Data/v2")), store.DataDirectory);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Ymmpx.PackAsync(input, At("new"), store, [], _ => false, Token));
        Assert.False(File.Exists(At("new")));
        await Assert.ThrowsAnyAsync<IOException>(() => Ymmpx.PackAsync(input, input, store, [], _ => true, Token));
        Assert.Equal("{}", File.ReadAllText(input));
    }

    [Theory]
    [InlineData(YmmpxFormatDetectionStatus.InvalidArchive)]
    [InlineData(YmmpxFormatDetectionStatus.InvalidDescriptor)]
    [InlineData(YmmpxFormatDetectionStatus.UnsupportedFutureVersion)]
    [InlineData(YmmpxFormatDetectionStatus.NotYmmpx)]
    public async Task RejectWithoutFallback(YmmpxFormatDetectionStatus status)
    {
        var path = At("bad");
        if (status == YmmpxFormatDetectionStatus.InvalidArchive) File.WriteAllText(path, "bad");
        else
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            if (status != YmmpxFormatDetectionStatus.NotYmmpx)
            {
                zip.CreateEntry("project.ymmp");
                zip.CreateEntry("links.json");
                zip.CreateEntry(PackageManifest.FileName);
                if (status == YmmpxFormatDetectionStatus.UnsupportedFutureVersion)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(YmmpxFormatDescriptor.FileName).Open());
                    writer.Write(YmmpxFormatDescriptorSerializer.Serialize(new(3, 0, PackageManifest.FileName)));
                }
            }
        }
        Assert.Equal(status, (await Ymmpx.DetectAsync(path, Token)).Status);
        var error = await Assert.ThrowsAsync<YmmpxFormatException>(() => Ymmpx.ExtractAsync(path, At("out"), Token));
        Assert.Equal(status, error.Detection.Status);
        Assert.False(Directory.Exists(At("out")));
    }

    [Fact]
    public async Task InvalidUtf8WithBomDoesNotPublish()
    {
        using (var zip = ZipFile.Open(At("badEncoding"), ZipArchiveMode.Create))
        {
            using (var links = new StreamWriter(zip.CreateEntry("links.json").Open())) links.Write("{}");
            using var project = zip.CreateEntry("project.ymmp").Open();
            project.Write([0xef, 0xbb, 0xbf, 123, 34, 0xff, 34, 58, 49, 125]);
        }
        await Assert.ThrowsAsync<LegacyV1ReadException>(() => Ymmpx.ExtractAsync(At("badEncoding"), At("out"), Token));
        Assert.False(Directory.Exists(At("out")));
    }

    [Fact]
    public async Task LegacyTraversalRejectedBeforeWriting()
    {
        using (var zip = ZipFile.Open(At("unsafe"), ZipArchiveMode.Create))
        {
            zip.CreateEntry("project.ymmp");
            zip.CreateEntry("links.json");
            zip.CreateEntry("../escape");
        }
        var ex = await Assert.ThrowsAsync<LegacyV1ReadException>(() => Ymmpx.ExtractAsync(At("unsafe"), At("out"), Token));
        Assert.Equal(LegacyV1ReadError.UnsafePath, ex.Error);
        Assert.False(File.Exists(At("escape")));
    }
}
