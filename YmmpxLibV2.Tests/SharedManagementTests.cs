using System.IO.Compression;
using System.Text.Json.Nodes;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class SharedManagementTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ymmpx-management-").FullName;
    private string At(string name) => Path.Combine(root, name);
    private SharedDataStore Store => new(At("Data"));
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task CurrentReaderNeverTreatsAnOptionalSourceListAsResourceData()
    {
        File.WriteAllText(At("project.ymmp"), """{"FilePath":"absent.png"}""");
        await YmmpxV2Writer.WriteAsync(new(At("project.ymmp"), At("sample.ymmpx")), Token);
        using (var archive = ZipFile.Open(At("sample.ymmpx"), ZipArchiveMode.Update))
        {
            var entry = archive.CreateEntry("sources.v1.json");
            using var output = entry.Open();
            output.Write("""
                {"schemaVersion":1,"sources":[{"id":"a","mode":"LinkOnly","kind":"Material",
                "name":"absent.png","provider":"AuthorSite","url":"https://example.org/item",
                "sourceStatus":"Unverified","targets":["/FilePath"]}]}
                """u8);
        }
        await using var input = File.OpenRead(At("sample.ymmpx"));
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        Assert.Empty(session.Package.Resources);
        Assert.Empty(ProjectResourceReferenceMapper.FromPackage(session.Package));
        await YmmpxPackageExtractor.ExtractAsync(session, At("out"), cancellationToken: Token);
        Assert.Equal("project.ymmp", Path.GetFileName(Assert.Single(Directory.GetFiles(At("out"), "*", SearchOption.AllDirectories))));
    }

    [Fact]
    public async Task CannotCarryReviewAcrossSourceChanges()
    {
        var item = new DependencyInfo(Guid.NewGuid(), "A", DependencyKind.CharacterArt,
            CommonsId: "nc123", SourceStatus: InformationStatus.UserChecked);
        var saved = await Store.SaveCatalogAsync(new(Guid.Empty, [item]), Token);
        var changed = item with { CommonsId = "nc456" };
        await Assert.ThrowsAsync<ArgumentException>(() => Store.SaveCatalogAsync(saved with { Value = [changed] }, Token));
        var pending = await Store.SaveCatalogAsync(saved with
        { Value = [changed with { SourceStatus = InformationStatus.Unverified }] }, Token);
        Assert.Equal(InformationStatus.Unverified, pending.Value[0].SourceStatus);
        var reviewed = await Store.SaveCatalogAsync(pending with { Value = [changed] }, Token);
        Assert.Equal(InformationStatus.UserChecked, reviewed.Value[0].SourceStatus);
    }

    [Fact]
    public async Task WriterRefusesStorageAsOutputAndHonorsOneOffOverrides()
    {
        var settings = new SharedSettings { IncludeResources = false, ExcludedExtensions = [".png"] };
        var saved = await Store.SaveSettingsAsync(new(Guid.Empty, settings), Token);
        File.WriteAllText(At("a.png"), "content");
        File.WriteAllText(At("project.ymmp"), """{"FilePath":"a.png"}""");
        var options = Store.CreateWriteOptions(settings, new(IncludeResources: true, ExcludedExtensions: []));
        await Assert.ThrowsAsync<ArgumentException>(() => YmmpxV2Writer.WriteAsync(
            new(At("project.ymmp"), At("Data/settings.json"), true) { Options = options }, Token));
        await YmmpxV2Writer.WriteAsync(new(At("project.ymmp"), At("a.ymmpx")) { Options = options }, Token);
        using var zip = ZipFile.OpenRead(At("a.ymmpx"));
        Assert.NotNull(zip.GetEntry("resources/a.png"));
        Assert.Equal(saved.Revision, (await Store.LoadSettingsAsync(Token)).Revision);
    }

    [Fact]
    public async Task DoesNotOverwriteUnknownBackupOrStrayTemp()
    {
        var saved = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        File.WriteAllText(At("Data/settings.json.bak"), "unknown");
        File.WriteAllText(At("Data/settings.json.abandoned.tmp"), "partial");
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveSettingsAsync(saved, Token));
        Assert.Equal("unknown", File.ReadAllText(At("Data/settings.json.bak")));
        Assert.Equal("partial", File.ReadAllText(At("Data/settings.json.abandoned.tmp")));
        Assert.Equal(saved.Revision, (await Store.LoadSettingsAsync(Token)).Revision);
    }

    [Fact]
    public async Task CatalogConflictAndCorruptionDoNotAffectSettings()
    {
        var settings = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        var initial = await Store.LoadCatalogAsync(Token);
        var first = await Store.SaveCatalogAsync(initial with
        { Value = [new(Guid.NewGuid(), "one", DependencyKind.Font)] }, Token);
        await Assert.ThrowsAsync<SharedDataConflictException>(() => Store.SaveCatalogAsync(initial, Token));
        File.WriteAllText(At("Data/dependencies.json"), "{");
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveCatalogAsync(first, Token));
        Assert.Equal("{", File.ReadAllText(At("Data/dependencies.json")));
        Assert.Equal(settings.Revision, (await Store.LoadSettingsAsync(Token)).Revision);
    }

    [Fact]
    public async Task DefaultsRoundTripAndOperationDoesNotChangeEnvironment()
    {
        var start = await Store.LoadSettingsAsync(Token);
        Assert.Equal(Guid.Empty, start.Revision);
        Assert.True(start.Value.IncludeResources);
        Assert.True(start.Value.IncludeProjectUiSettings);
        Assert.False(start.Value.AllowSourceLinks);
        Assert.False(start.Value.CheckOriginalPath);
        Assert.Empty(start.Value.SearchFolders);
        Assert.False(File.Exists(At("Data/settings.json")));
        var saved = await Store.SaveSettingsAsync(start with
        {
            Value = new() { IncludeResources = false, SearchFolders = [At("素材")], ExcludedExtensions = [".WAV"],
                ExcludedResources = ["sample.png"], AllowSourceLinks = true }
        }, Token);
        Assert.NotEqual(Guid.Empty, saved.Revision);
        var read = await Store.LoadSettingsAsync(Token);
        Assert.Equal(saved.Revision, read.Revision);
        var effective = read.Value.Resolve(new(IncludeResources: true, ExcludedExtensions: [], AllowSourceLinks: false));
        Assert.True(effective.IncludeResources);
        Assert.False(effective.AllowSourceLinks);
        Assert.Empty(effective.ExcludedExtensions);
        Assert.Equal("sample.png", Assert.Single(effective.ExcludedResources));
        Assert.Equal(At("素材"), Assert.Single(effective.SearchFolders));
        Assert.False(read.Value.IncludeResources);
        Assert.Equal(".WAV", Assert.Single(read.Value.ExcludedExtensions));
        Assert.True(read.Value.AllowSourceLinks);
        var other = new SharedDataStore(At("other"));
        Assert.Equal(Guid.Empty, (await other.LoadSettingsAsync(Token)).Revision);
    }

    [Fact]
    public async Task CatalogRoundTripsUnknownsKindsAndIndependentChecks()
    {
        var snapshot = await Store.LoadCatalogAsync(Token);
        var entries = Enum.GetValues<DependencyKind>().Select(kind => new DependencyInfo(Guid.NewGuid(), "素材", kind)).ToArray();
        entries[0] = entries[0] with
        {
            Author = "作者", Version = "1.2", Length = 1234, Sha256 = new string('A', 64),
            SourceUrl = "https://example.org/作品", CommonsId = "nc123", License = "利用条件の原文を参照",
            Redistribution = RedistributionStatus.ReportedProhibited, MetadataStatus = InformationStatus.UserChecked
        };
        var saved = await Store.SaveCatalogAsync(snapshot with { Value = entries }, Token);
        var loaded = await Store.LoadCatalogAsync(Token);
        Assert.Equal(entries, loaded.Value.ToArray());
        Assert.Equal(InformationStatus.Unverified, loaded.Value[0].SourceStatus);
        Assert.Null(loaded.Value[1].Length);
        Assert.Null(loaded.Value[1].Author);
        Assert.Null(loaded.Value[1].Sha256);
        Assert.Equal(RedistributionStatus.Unknown, loaded.Value[1].Redistribution);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Store.SaveCatalogAsync(saved with { Value = [entries[0], entries[0]] }, Token));
        Assert.Equal(saved.Revision, (await Store.LoadCatalogAsync(Token)).Revision);
        Assert.Equal(Guid.Empty, (await Store.LoadSettingsAsync(Token)).Revision);
    }

    [Theory]
    [InlineData("file:///C:/secret")]
    [InlineData("http://example.org")]
    [InlineData("https://user:password@example.org")]
    [InlineData("unknown")]
    public async Task UnsafeUrlsAreNotStored(string url)
    {
        var entry = new DependencyInfo(Guid.NewGuid(), "font", DependencyKind.Font, SourceUrl: url);
        await Assert.ThrowsAsync<ArgumentException>(() => Store.SaveCatalogAsync(new(Guid.Empty, [entry]), Token));
        Assert.False(File.Exists(At("Data/dependencies.json")));
    }

    [Fact]
    public async Task RejectsIncompleteOrInvalidMetadata()
    {
        var item = new DependencyInfo(Guid.NewGuid(), "a", DependencyKind.Plugin);
        foreach (var invalid in new[]
        {
            item with { Id = Guid.Empty }, item with { Name = " " }, item with { Kind = (DependencyKind)99 },
            item with { Length = -1 }, item with { Sha256 = "bad" }, item with { CommonsId = "nc?" },
            item with { SourceStatus = InformationStatus.UserChecked },
            item with { Redistribution = RedistributionStatus.ReportedAllowed }
        })
            await Assert.ThrowsAsync<ArgumentException>(() => Store.SaveCatalogAsync(new(Guid.Empty, [invalid]), Token));
    }

    [Fact]
    public async Task InvalidSettingsLeaveExistingDataIntact()
    {
        var saved = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        var before = File.ReadAllBytes(At("Data/settings.json"));
        foreach (var invalid in new SharedSettings[]
        {
            new() { SearchFolders = ["relative"] }, new() { ExcludedExtensions = ["*.png"] },
            new() { ExcludedResources = [" "] }, new() { SearchFolders = null! }
        })
            await Assert.ThrowsAsync<ArgumentException>(() => Store.SaveSettingsAsync(saved with { Value = invalid }, Token));
        Assert.Equal(before, File.ReadAllBytes(At("Data/settings.json")));
    }

    [Theory]
    [InlineData("broken")]
    [InlineData("future")]
    [InlineData("changed")]
    [InlineData("duplicate")]
    public async Task DamagedDataNeverFallsBackOrOverwritesBackup(string damage)
    {
        var v1 = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        var path = At("Data/settings.json");
        var good = File.ReadAllBytes(path);
        var v2 = await Store.SaveSettingsAsync(v1 with { Value = new() { IncludeResources = false } }, Token);
        var text = File.ReadAllText(path);
        var broken = damage switch
        {
            "future" => text.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"),
            "changed" => text.Replace("\"includeResources\":false", "\"includeResources\":true"),
            "duplicate" => "{\"schemaVersion\":1," + text[1..],
            _ => "{"
        };
        Assert.NotEqual(text, broken);
        File.WriteAllText(path, broken);
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.LoadSettingsAsync(Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveSettingsAsync(v2, Token));
        Assert.Equal(broken, File.ReadAllText(path));
        Assert.Equal(good, File.ReadAllBytes(path + ".bak"));
    }

    [Fact]
    public async Task MissingPrimaryWithBackupRequiresManualRecovery()
    {
        var saved = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        File.Move(At("Data/settings.json"), At("Data/settings.json.bak"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.LoadSettingsAsync(Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.SaveSettingsAsync(saved, Token));
        Assert.False(File.Exists(At("Data/settings.json")));
    }

    [Fact]
    public async Task CompetingConsumersHaveExactlyOneWinner()
    {
        var revision = await Store.LoadSettingsAsync(Token);
        var attempts = Enumerable.Range(0, 12).Select(async i =>
        {
            try
            {
                await Store.SaveSettingsAsync(revision with { Value = new() { ExcludedResources = [$"{i}.png"] } }, Token);
                return i;
            }
            catch (SharedDataConflictException) { return -1; }
        });
        var winner = Assert.Single(await Task.WhenAll(attempts), i => i >= 0);
        Assert.Equal($"{winner}.png", Assert.Single((await Store.LoadSettingsAsync(Token)).Value.ExcludedResources));
    }

    [Fact]
    public async Task LockWaitCanBeCancelledAndRetried()
    {
        var first = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using (File.Open(At("Data/settings.json.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            cancel.CancelAfter(100);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.SaveSettingsAsync(first, cancel.Token));
        }
        Assert.Equal(first.Revision, (await Store.LoadSettingsAsync(Token)).Revision);
        Assert.NotEqual(first.Revision, (await Store.SaveSettingsAsync(first, Token)).Revision);
    }

    [Fact]
    public async Task FailedPublicationLeavesCurrentDocumentReadable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires Windows delete sharing rules.");
        var saved = await Store.SaveSettingsAsync(new(Guid.Empty, new()), Token);
        var path = At("Data/settings.json");
        var before = File.ReadAllBytes(path);
        using (File.OpenRead(path))
        {
            var error = await Record.ExceptionAsync(() => Store.SaveSettingsAsync(saved with { Value = new() { IncludeResources = false } }, Token));
            Assert.True(error is UnauthorizedAccessException or IOException);
        }
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(saved.Revision, (await Store.LoadSettingsAsync(Token)).Revision);
        Assert.Empty(Directory.GetFiles(At("Data"), "*.tmp"));
    }

    [Fact]
    public async Task RecoveryUsesOnlyExplicitLocations()
    {
        File.WriteAllText(At("private.png"), "image");
        var hash = await ResourceIdentity.CreateAsync(At("private.png"), Token);
        var resource = new PackageManifestResource(hash.OriginalPath, hash.FileName, hash.Length, hash.Sha256, "resources/a.png");
        var defaults = new SharedSettings();
        Assert.Empty((await defaults.FindCandidatesAsync(resource, Token)).Candidates);
        var enabled = defaults.Resolve(new(CheckOriginalPath: true));
        Assert.Equal(At("private.png"), Assert.Single((await enabled.FindCandidatesAsync(resource, Token)).Candidates).Path);
        Directory.CreateDirectory(At("search"));
        File.Copy(At("private.png"), At("search/renamed.png"));
        var scoped = defaults.Resolve(new(SearchFolders: [At("search")]));
        Assert.Equal(Path.GetFullPath(At("search/renamed.png")), Assert.Single((await scoped.FindCandidatesAsync(resource, Token)).Candidates).Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriterUsesRulesAndNeverAddsTheStore(bool include)
    {
        var settings = new SharedSettings { IncludeResources = include, IncludeProjectUiSettings = false,
            ExcludedExtensions = [".WAV"], ExcludedResources = ["omit.png"], AllowSourceLinks = true };
        await Store.SaveSettingsAsync(new(Guid.Empty, settings), Token);
        await Store.SaveCatalogAsync(new(Guid.Empty, [new(Guid.NewGuid(), "secret", DependencyKind.Material)]), Token);
        foreach (var name in new[] { "keep.png", "omit.png", "omit.wav" }) File.WriteAllText(At(name), name);
        File.WriteAllText(At("test.ymmp"), """
            {"LayoutXml":"x","Items":[{"FilePath":"keep.png"},{"FilePath":"omit.png"},{"FilePath":"omit.wav"},
            {"FilePath":"Data/settings.json"},{"FilePath":"Data/dependencies.json"}]}
            """);
        await YmmpxV2Writer.WriteAsync(new(At("test.ymmp"), At("test.ymmpx")) { Options = Store.CreateWriteOptions(settings) }, Token);
        using var archive = ZipFile.OpenRead(At("test.ymmpx"));
        Assert.Equal(include ? 4 : 3, archive.Entries.Count);
        Assert.Equal(include, archive.GetEntry("resources/keep.png") is not null);
        using var reader = new StreamReader(archive.GetEntry("project.ymmp")!.Open());
        var project = JsonNode.Parse(await reader.ReadToEndAsync(Token))!.AsObject();
        Assert.False(project.ContainsKey("LayoutXml"));
        Assert.Equal("omit.wav", project["Items"]![2]!["FilePath"]!.GetValue<string>());
    }
}
