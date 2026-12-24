using System.Diagnostics;
using System.IO.Compression;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class DataSafetyTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ymmpx-safe-").FullName;
    private string At(string name) => Path.Combine(root, name);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose()
    {
        var link = At("out/resources");
        if (new DirectoryInfo(link).LinkTarget is not null)
            Directory.Delete(link);
        Directory.Delete(root, true);
    }

    public DataSafetyTests()
    {
        File.WriteAllText(At("source.ymmp"), """{"Items":[{"FilePath":"a.png"},{"FilePath":"b.png"}]}""");
        File.WriteAllText(At("a.png"), "first");
        File.WriteAllText(At("b.png"), "other");
    }

    private Task Write(string output = "result.ymmpx", YmmpxV2WriteOptions? options = null, CancellationToken? token = null) =>
        YmmpxV2Writer.WriteAsync(new(At("source.ymmp"), At(output), true) { Options = options }, token ?? Token);

    [Theory]
    [InlineData("source.ymmp")]
    [InlineData("a.png")]
    [InlineData("b.png")]
    public async Task ProtectsInputsIncludingExclusions(string name)
    {
        var before = File.ReadAllBytes(At(name));
        await Assert.ThrowsAsync<ArgumentException>(() => Write(name, new() { ExcludedResources = ["b.png"] }));
        Assert.Equal(before, File.ReadAllBytes(At(name)));
    }

    [Fact]
    public async Task ProtectsHardLink()
    {
        await LinkAsync(At("alias"), At("b.png"), false);
        await Assert.ThrowsAsync<ArgumentException>(() => Write("alias"));
        Assert.Equal("other", File.ReadAllText(At("alias")));
    }

    private sealed class Callback(YmmpxV2WriteStage stage, Action action) : IProgress<YmmpxV2WriteProgress>
    {
        public void Report(YmmpxV2WriteProgress value) { if (value.Stage == stage) action(); }
    }

    [Fact]
    public async Task CancelAtFinalizingPreservesExistingArchive()
    {
        File.WriteAllText(At("output"), "old");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Write("output", new()
        { Progress = new Callback(YmmpxV2WriteStage.Finalizing, stop.Cancel) }, stop.Token));
        Assert.Equal("old", File.ReadAllText(At("output")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task ExistingDestinationEditedInPlaceSurvivesApprovedOverwrite()
    {
        var path = At("output");
        File.WriteAllText(path, "approved");
        await Assert.ThrowsAsync<IOException>(() => Write("output", new()
        { Progress = new Callback(YmmpxV2WriteStage.Finalizing, () => File.AppendAllText(path, "changed")) }));
        Assert.Equal("approvedchanged", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task ExtractDoesNotReplaceDestinationEditedWhileStaging()
    {
        await Write();
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        Directory.CreateDirectory(At("out"));
        var path = At("out/source.ymmp");
        File.WriteAllText(path, "old");
        var provider = new Intercept(session, () => File.WriteAllText(path, "a newer project"));
        await Assert.ThrowsAsync<YmmpxExtractionException>(() => YmmpxPackageExtractor.ExtractAsync(
            provider, At("out"), new() { OverwritePolicy = YmmpxOverwritePolicy.Overwrite }, Token));
        Assert.Equal("a newer project", File.ReadAllText(path));
        Assert.False(File.Exists(At("out/resources/a.png")));
    }

    [Fact]
    public async Task DoesNotReplaceLateArrival()
    {
        await Assert.ThrowsAsync<IOException>(() => Write("output", new()
        { Progress = new Callback(YmmpxV2WriteStage.Finalizing, () => File.WriteAllText(At("output"), "late")) }));
        Assert.Equal("late", File.ReadAllText(At("output")));
    }

    [Fact]
    public async Task RejectsChangedInputAfterHashing()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(options: new()
        { Progress = new Callback(YmmpxV2WriteStage.WritingPackage, () => File.WriteAllText(At("a.png"), "wrong")) }));
        Assert.False(File.Exists(At("result.ymmpx")));
    }

    [Theory]
    [InlineData("resources/../x")]
    [InlineData("resources/.. /x")]
    [InlineData("resources/./x")]
    [InlineData("resources//x")]
    [InlineData("resources/a.")]
    [InlineData("resources/nul.png")]
    [InlineData("resources/COM1.txt")]
    [InlineData("resources/aux:stream")]
    public void RejectsUnsafeNames(string path) =>
        Assert.Throws<ArgumentException>(() => PackagePathValidator.NormalizeRelativePath(path, "path"));

    [Fact]
    public async Task SameLengthCorruptionDoesNotPublishEarlierFiles()
    {
        await Write();
        using (var zip = ZipFile.Open(At("result.ymmpx"), ZipArchiveMode.Update))
        {
            using var entry = zip.GetEntry("resources/b.png")!.Open();
            entry.Write("wrong"u8);
        }
        Directory.CreateDirectory(At("out/resources"));
        File.WriteAllText(At("out/source.ymmp"), "old");
        File.WriteAllText(At("out/resources/a.png"), "keep");
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        var error = await Assert.ThrowsAsync<YmmpxExtractionException>(() =>
            YmmpxPackageExtractor.ExtractAsync(session, At("out"), new() { OverwritePolicy = YmmpxOverwritePolicy.Overwrite }, Token));
        Assert.Equal(YmmpxExtractionError.ResourceWriteFailed, error.Error);
        Assert.Equal("old", File.ReadAllText(At("out/source.ymmp")));
        Assert.Equal("keep", File.ReadAllText(At("out/resources/a.png")));
        Assert.False(File.Exists(At("out/resources/b.png")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RejectsLinkedDestination()
    {
        await Write();
        Directory.CreateDirectory(At("outside"));
        Directory.CreateDirectory(At("out"));
        var link = At("out/resources");
        await LinkAsync(link, At("outside"), true);
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        var error = await Assert.ThrowsAsync<YmmpxExtractionException>(() =>
            YmmpxPackageExtractor.ExtractAsync(session, At("out"), cancellationToken: Token));
        Assert.Equal(YmmpxExtractionError.UnsafePath, error.Error);
        Assert.Empty(Directory.GetFiles(At("outside")));
        Assert.False(File.Exists(At("out/source.ymmp")));
    }

    [Fact]
    public async Task ProtectsLayerOnlyPsdReference()
    {
        File.WriteAllText(At("source.ymmp"), """{"FilePath":"a.png","EnableLayersFilePath":"other.psd","EnableLayers":[]}""");
        File.WriteAllText(At("other.psd"), "layers");
        await Assert.ThrowsAsync<ArgumentException>(() => Write("other.psd"));
        Assert.Equal("layers", File.ReadAllText(At("other.psd")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProtectsSequenceWhenRepresentativeExcludedOrMissing(bool present)
    {
        File.WriteAllText(At("source.ymmp"), """{"$type":"YukkuriMovieMaker.Project.Items.VideoItem, YMM","FilePath":"frame001.png"}""");
        if (present) File.WriteAllText(At("frame001.png"), "frame1");
        File.WriteAllText(At("frame002.png"), "frame2");
        await Assert.ThrowsAsync<ArgumentException>(() => Write("frame002.png", new() { ExcludedResources = ["frame001.png"] }));
        Assert.Equal("frame2", File.ReadAllText(At("frame002.png")));
    }

    [Fact]
    public async Task RejectsReplacedDestinationAtFinalizing()
    {
        File.WriteAllText(At("output"), "original");
        await Assert.ThrowsAsync<IOException>(() => Write("output", new()
        {
            Progress = new Callback(YmmpxV2WriteStage.Finalizing, () =>
            {
                File.Move(At("output"), At("previous"));
                File.WriteAllText(At("output"), "new");
            })
        }));
        Assert.Equal("new", File.ReadAllText(At("output")));
        Assert.Equal("original", File.ReadAllText(At("previous")));
    }

    [Fact]
    public async Task CanReplaceUnrelatedArchive()
    {
        File.WriteAllText(At("output"), "old");
        await Write("output");
        using var archive = ZipFile.OpenRead(At("output"));
        Assert.NotNull(archive.GetEntry("resources/a.png"));
    }

    [Theory]
    [InlineData("bad/../")]
    [InlineData("bad/aux.png")]
    [InlineData("bad/.. /file")]
    public async Task RejectsUnsafeZipEntriesEvenIfNotListed(string name)
    {
        await Write();
        using (var archive = ZipFile.Open(At("result.ymmpx"), ZipArchiveMode.Update))
            archive.CreateEntry(name);
        await using var input = File.OpenRead(At("result.ymmpx"));
        await Assert.ThrowsAsync<ArgumentException>(() => YmmpxV2Reader.OpenAsync(input, Token));
    }

    private sealed class Intercept(YmmpxPackageSession session, Action action) : IYmmpxResourceContentProvider
    {
        public LoadedYmmpxPackage Package => session.Package;

        public ValueTask<Stream> OpenResourceReadAsync(LoadedYmmpxResource resource, CancellationToken cancellationToken = default)
        {
            if (resource.FileName == "b.png") action();
            return session.OpenResourceReadAsync(resource, cancellationToken);
        }
    }

    [Fact]
    public async Task CancelDuringExtractionPreservesExistingFiles()
    {
        await Write();
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Directory.CreateDirectory(At("out/resources"));
        File.WriteAllText(At("out/resources/a.png"), "old");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            YmmpxPackageExtractor.ExtractAsync(new Intercept(session, stop.Cancel), At("out"),
                new() { OverwritePolicy = YmmpxOverwritePolicy.Overwrite }, stop.Token));
        Assert.Equal("old", File.ReadAllText(At("out/resources/a.png")));
        Assert.False(File.Exists(At("out/source.ymmp")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RollbackPreservesExternalEdits(bool replaced, bool editBackup)
    {
        var path = At("file");
        if (replaced) File.WriteAllText(path, "previous");
        var file = new YmmpxPackageExtractor.PendingFile(path, new PackageOutputInputGuard(path));
        await file.StageAsync(stream => stream.WriteAsync(new byte[] { 1, 2 }, Token).AsTask(), Token);
        file.Commit();
        var target = editBackup ? Assert.Single(Directory.GetFiles(root, "*.bak")) : path;
        File.WriteAllText(target, "externally edited");
        file.TryRestore();
        if (editBackup) file.DiscardBackup();
        Assert.Equal("externally edited", File.ReadAllText(target));
        if (replaced) Assert.Single(Directory.GetFiles(root, "*.bak"));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task DoesNotPublishOrDeleteSubstitutedTemp()
    {
        await Write();
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        var provider = new Intercept(session, () =>
        {
            var tmp = Assert.Single(Directory.GetFiles(At("out/resources"), "*.tmp"));
            File.Move(tmp, At("original"));
            File.WriteAllText(tmp, "other");
        });
        await Assert.ThrowsAsync<YmmpxExtractionException>(() =>
            YmmpxPackageExtractor.ExtractAsync(provider, At("out"), cancellationToken: Token));
        Assert.Equal("other", File.ReadAllText(Assert.Single(Directory.GetFiles(At("out/resources"), "*.tmp"))));
        Assert.False(File.Exists(At("out/resources/a.png")));
    }

    [Fact]
    public async Task LockedProjectRollsBackNewAndReplacedResources()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows file sharing semantics required.");
        await Write();
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        Directory.CreateDirectory(At("out/resources"));
        File.WriteAllText(At("out/resources/a.png"), "old");
        File.WriteAllText(At("out/source.ymmp"), "locked");
        await using var locked = File.OpenRead(At("out/source.ymmp"));
        var failure = await Assert.ThrowsAsync<YmmpxExtractionException>(() =>
            YmmpxPackageExtractor.ExtractAsync(session, At("out"), new() { OverwritePolicy = YmmpxOverwritePolicy.Overwrite }, Token));
        Assert.Equal(YmmpxExtractionError.ResourceWriteFailed, failure.Error);
        Assert.Equal("old", File.ReadAllText(At("out/resources/a.png")));
        Assert.Equal("locked", File.ReadAllText(At("out/source.ymmp")));
        Assert.False(File.Exists(At("out/resources/b.png")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(root, "*.bak", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task NeverReplacesOpenInputArchive()
    {
        Directory.CreateDirectory(At("out"));
        await Write("out/source.ymmp");
        var before = File.ReadAllBytes(At("out/source.ymmp"));
        await using var input = File.Open(At("out/source.ymmp"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        var error = await Assert.ThrowsAsync<YmmpxExtractionException>(() =>
            YmmpxPackageExtractor.ExtractAsync(session, At("out"), new() { OverwritePolicy = YmmpxOverwritePolicy.Overwrite }, Token));
        Assert.Equal(YmmpxExtractionError.UnsafePath, error.Error);
        Assert.Equal(before, File.ReadAllBytes(At("out/source.ymmp")));
    }

    [Theory]
    [InlineData(YmmpxOverwritePolicy.FailIfExists)]
    [InlineData(YmmpxOverwritePolicy.Overwrite)]
    public async Task ProtectsLateExtractionDestination(YmmpxOverwritePolicy policy)
    {
        await Write();
        await using var input = File.OpenRead(At("result.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        var provider = new Intercept(session, () => File.WriteAllText(At("out/resources/a.png"), "late"));
        await Assert.ThrowsAsync<YmmpxExtractionException>(() =>
            YmmpxPackageExtractor.ExtractAsync(provider, At("out"), new() { OverwritePolicy = policy }, Token));
        Assert.Equal("late", File.ReadAllText(At("out/resources/a.png")));
        Assert.False(File.Exists(At("out/source.ymmp")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RejectsWriterJunctionAncestor()
    {
        Directory.CreateDirectory(At("outside"));
        Directory.CreateDirectory(At("out"));
        await LinkAsync(At("out/resources"), At("outside"), true);
        await Assert.ThrowsAsync<IOException>(() => Write("out/resources/test.ymmpx"));
        Assert.Empty(Directory.GetFiles(At("outside")));
    }

    [Fact]
    public async Task CallbackFailureLeavesNoPartialArchive()
    {
        File.WriteAllText(At("output"), "keep");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Write("output", new()
        {
            Progress = new Callback(YmmpxV2WriteStage.WritingResource, () => throw new InvalidOperationException("test"))
        }));
        Assert.Equal("keep", File.ReadAllText(At("output")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task SharedStoreExcludesCatalogHardLinks()
    {
        var store = new SharedDataStore(At("Data"));
        await store.SaveCatalogAsync(new(Guid.Empty, [new(Guid.NewGuid(), "private", DependencyKind.Font)]), Token);
        await LinkAsync(At("alias.json"), At("Data/dependencies.json"), false);
        File.WriteAllText(At("source.ymmp"), """{"FilePath":"alias.json"}""");
        await Write(options: store.CreateWriteOptions(new()));
        using var archive = ZipFile.OpenRead(At("result.ymmpx"));
        Assert.Equal(3, archive.Entries.Count);
        Assert.Null(archive.GetEntry("resources/alias.json"));
    }

    [Fact]
    public async Task SharedStoreRefusesJunctionAncestor()
    {
        Directory.CreateDirectory(At("outside"));
        Directory.CreateDirectory(At("out"));
        await LinkAsync(At("out/resources"), At("outside"), true);
        var store = new SharedDataStore(At("out/resources/Data"));
        await Assert.ThrowsAsync<IOException>(() => store.SaveSettingsAsync(new(Guid.Empty, new()), Token));
        Assert.Empty(Directory.GetFileSystemEntries(At("outside")));
    }

    private static async Task LinkAsync(string link, string target, bool directory)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            info.Environment["LINK_KIND"] = directory ? "Junction" : "HardLink";
            info.Environment["LINK_PATH"] = link;
            info.Environment["TARGET_PATH"] = target;
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add("New-Item -ItemType $env:LINK_KIND -Path $env:LINK_PATH -Target $env:TARGET_PATH -ErrorAction Stop | Out-Null");
            using var process = Process.Start(info)!;
            await process.WaitForExitAsync(Token);
            Assert.Equal(0, process.ExitCode);
        }
        else if (directory) Directory.CreateSymbolicLink(link, target);
        else
        {
            using var process = Process.Start(new ProcessStartInfo("ln") { ArgumentList = { target, link } })!;
            await process.WaitForExitAsync(Token);
            Assert.Equal(0, process.ExitCode);
        }
    }
}
