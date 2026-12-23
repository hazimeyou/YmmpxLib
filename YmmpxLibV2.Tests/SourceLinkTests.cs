using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class SourceLinkTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ymmpx-sources-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private string At(string name) => Path.GetFullPath(Path.Combine(root, name));
    private SharedDataStore Store => new(At("Data"));
    private SharedSettings Settings => new() { AllowSourceLinks = true, SearchFolders = [At("pool")] };
    private YmmpxV2WriteRequest Request => new(At("p.ymmp"), At("a.ymmpx"));
    public void Dispose() => Directory.Delete(root, true);

    private void Make(string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), content);
    }

    private async Task<DependencyInfo> Item(string name)
    {
        var identity = await ResourceIdentity.CreateAsync(At(name), Token);
        return new(Guid.NewGuid(), name, DependencyKind.Material, "privateAuthor", identity.Length, identity.Sha256,
            "privateVersion", "https://example.org/download", License: "privateLicense", SourceStatus: InformationStatus.UserChecked);
    }

    private Task Write(params SourceChoice[] choices) =>
        YmmpxV2Writer.WriteWithSourcesAsync(Request, Store, Settings, choices, _ => true, Token);

    private async Task<LoadedYmmpxPackage> Read()
    {
        await using var input = File.OpenRead(Request.OutputPath);
        await using var session = await YmmpxV2Reader.OpenAsync(input, Token);
        return session.Package;
    }

    [Fact]
    public async Task MixedPackageRecoversOnlyChosenPsdAndKeepsUnknownSettings()
    {
        Make("face.psd", "art");
        Make("file.wav", "sound");
        Make("skip.png", "privateBytes");
        Make("p.ymmp", JsonSerializer.Serialize(new { Items = new object[] {
            new { FilePath = At("face.psd"), EnableLayersFilePath = At("face.psd"), EnableLayers = new[] { "eye" } },
            new { FilePath = "file.wav" }, new { FilePath = "skip.png" } }, Unknown = 17 }));
        var art = (await Item("face.psd")) with { Kind = DependencyKind.CharacterArt };
        await Store.SaveCatalogAsync(new(Guid.Empty, [art, art with { Id = Guid.NewGuid(), Name = "hidden" }]), Token);
        var choices = new SourceChoice[] {
            new(At("face.psd"), SourceMode.LinkOnly, art.Id, SourceProvider.AuthorSite, SourceFields.Identity),
            new("file.wav", SourceMode.File), new("skip.png", SourceMode.Exclude) };
        SourcePreview? preview = null;
        await YmmpxV2Writer.WriteWithSourcesAsync(Request, Store, Settings, choices, p => { preview = p; return true; }, Token);
        Assert.NotNull(preview);
        Assert.Contains("skip.png", preview.ProjectJson);
        Assert.DoesNotContain(root, preview.ProjectJson);
        foreach (var text in new[] { "private", "hidden", art.Id.ToString(), root, "Data", "pool" })
            Assert.DoesNotContain(text, preview.SourcesJson!);
        using (var zip = ZipFile.OpenRead(Request.OutputPath))
        {
            Assert.Equal(5, zip.Entries.Count);
            Assert.Single(zip.Entries, e => e.FullName.StartsWith("resources/"));
            Assert.NotNull(zip.GetEntry("resources/file.wav"));
        }
        var package = await Read();
        Assert.Null(package.Sources.Error);
        Assert.Equal("file.wav", Assert.Single(package.Resources).FileName);
        var link = Assert.Single(package.Sources.Links);
        Assert.Equal(InformationStatus.UserChecked, link.SourceStatus);
        Assert.Null(link.Redistribution);
        Assert.Equal("/Items/0/FilePath", Assert.Single(link.Targets));
        Make("pool/renamed.psd", "art");
        Make("pool/face.psd", "bad");
        var search = await package.Sources.FindAsync(link.Id, package.Project, Settings, Token);
        Assert.Single(search.Results[0].Candidates);
        var selection = search.Select(At("pool/renamed.psd"));
        var plan = ResourceRecoveryPlan.Create(package.Project, [selection], Token);
        await plan.SaveCopyAsync(At("new.ymmp"), Token);
        var json = JsonNode.Parse(File.ReadAllText(At("new.ymmp")))!;
        Assert.Equal(At("pool/renamed.psd"), (string?)json["Items"]![0]!["EnableLayersFilePath"]);
        Assert.Equal("eye", (string?)json["Items"]![0]!["EnableLayers"]![0]);
        Assert.Equal("skip.png", (string?)json["Items"]![2]!["FilePath"]);
        Assert.Equal("resources/file.wav", (string?)json["Items"]![1]!["FilePath"]);
        Assert.Equal(17, (int)json["Unknown"]!);
        var wrong = package.Project with { Content = package.Project.Content.Replace("face.psd", "other.psd") };
        await Assert.ThrowsAsync<InvalidDataException>(() => package.Sources.FindAsync(link.Id, wrong, Settings, Token));
        var moved = package.Project with { Content = package.Project.Content.Replace("Items", "Changed") };
        Assert.Throws<InvalidDataException>(() => ResourceRecoveryPlan.Create(moved, [selection], Token));
        Make("pool/renamed.psd", "bad");
        await Assert.ThrowsAsync<InvalidDataException>(() => plan.ApplyAsync(Token));
        Assert.Equal("art", File.ReadAllText(At("face.psd")));
    }

    [Fact]
    public async Task SequenceRequiresEveryFrameInOrderAndValidatesThemAgain()
    {
        Make("p.ymmp", """{"$type":"YukkuriMovieMaker.Project.Items.VideoItem, YMM","FilePath":"f9.png"}""");
        var frames = new[] { "f8.png", "f9.png", "f10.png" };
        foreach (var file in frames) { Make(file, file); Make("pool/" + file, file); }
        var item = await Item("f9.png");
        await Store.SaveCatalogAsync(new(Guid.Empty, [item]), Token);
        var choice = new SourceChoice("f9.png", SourceMode.LinkOnly, item.Id, SourceProvider.AuthorSite);
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(choice));
        await Write(choice with { Fields = SourceFields.Identity });
        var package = await Read();
        Assert.Empty(package.Resources);
        var link = Assert.Single(package.Sources.Links);
        Assert.Equal(frames, link.Frames!.Select(f => f.FileName));
        var search = await package.Sources.FindAsync(link.Id, package.Project, Settings, Token);
        var paths = frames.Select(f => At("pool/" + f)).ToArray();
        Assert.Throws<ArgumentException>(() => search.Select(paths.Reverse().ToArray()));
        var plan = ResourceRecoveryPlan.Create(package.Project, [search.Select(paths)], Token);
        await plan.SaveCopyAsync(At("out.ymmp"), Token);
        Assert.Equal(paths[1], (string?)JsonNode.Parse(File.ReadAllText(At("out.ymmp")))!["FilePath"]);
        using (var zip = ZipFile.Open(Request.OutputPath, ZipArchiveMode.Update))
            zip.CreateEntry($"external/{link.Id}/f8.png");
        Assert.NotNull((await Read()).Sources.Error);
        Make("pool/f8.png", "wrong!");
        await Assert.ThrowsAsync<InvalidDataException>(() => plan.ApplyAsync(Token));
    }

    [Fact]
    public async Task AllProvidersAndNonFileDependenciesRemainAdvisory()
    {
        Make("p.ymmp", """{"FilePath":"absent.png"}""");
        var items = new DependencyInfo[] {
            new(Guid.NewGuid(), "a", DependencyKind.Material, CommonsId: "nc123"),
            new(Guid.NewGuid(), "b", DependencyKind.Plugin, SourceUrl:"https://github.com/test/test/releases/tag/v1"),
            new(Guid.NewGuid(), "c", DependencyKind.Plugin, SourceUrl:"https://example.org/portal/1"),
            new(Guid.NewGuid(), "d", DependencyKind.Font, SourceUrl:"https://example.org/fonts/1"),
            new(Guid.NewGuid(), "e", DependencyKind.Font, SourceUrl:"https://example.org/author") };
        await Store.SaveCatalogAsync(new(Guid.Empty, items), Token);
        await Write(new("absent.png", SourceMode.LinkOnly, items[0].Id, SourceProvider.NiconiCommons),
            new(null, SourceMode.LinkOnly, items[1].Id, SourceProvider.GitHubRelease),
            new(null, SourceMode.LinkOnly, items[2].Id, SourceProvider.PluginPortal),
            new(null, SourceMode.LinkOnly, items[3].Id, SourceProvider.FontPublisher),
            new(null, SourceMode.LinkOnly, items[4].Id, SourceProvider.AuthorSite));
        var package = await Read();
        var sources = package.Sources;
        Assert.Equal(5, sources.Links.Select(l => l.Provider).Distinct().Count());
        Assert.Equal("nc123", sources.Links[0].CommonsId);
        Assert.All(sources.Links, l => Assert.Equal(InformationStatus.Unverified, l.SourceStatus));
        await Assert.ThrowsAsync<InvalidDataException>(() => sources.FindAsync(sources.Links[0].Id, package.Project, Settings, Token));
        foreach (var entry in sources.Links.Skip(1))
            await Assert.ThrowsAsync<NotSupportedException>(() => sources.FindAsync(entry.Id, package.Project, Settings, Token));
    }

    [Fact]
    public async Task ApprovalScopeAndConflictsFailClosed()
    {
        Make("p.ymmp", """{"FilePath":"x.wav"}""");
        Make("x.wav", "test");
        var item = await Item("x.wav");
        await Store.SaveCatalogAsync(new(Guid.Empty, [item]), Token);
        var link = new SourceChoice("x.wav", SourceMode.LinkOnly, item.Id, SourceProvider.AuthorSite);
        await Assert.ThrowsAsync<ArgumentException>(() => Write(link, link));
        await Assert.ThrowsAsync<ArgumentException>(() => Write(link, new("x.wav", SourceMode.File)));
        await Assert.ThrowsAsync<ArgumentException>(() => Write(link, new("x.wav", SourceMode.Exclude)));
        await Assert.ThrowsAsync<ArgumentException>(() => YmmpxV2Writer.WriteWithSourcesAsync(Request, Store,
            new(), [link], _ => true, Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => YmmpxV2Writer.WriteWithSourcesAsync(Request, Store,
            Settings, [link], _ => false, Token));
        Assert.False(File.Exists(Request.OutputPath));
        await Write();
        Assert.Empty((await Read()).Resources);
        using var archive = ZipFile.OpenRead(Request.OutputPath);
        Assert.Null(archive.GetEntry("sources.v1.json"));
    }

    private const string Valid = """
        {"schemaVersion":1,"sources":[{"id":"a","mode":"LinkOnly","kind":"Material","name":"sample",
        "provider":"AuthorSite","url":"https://example.org/download","sourceStatus":"Unverified","targets":["/FilePath"]}]}
        """;

    private async Task Inject(string json, string name = "sources.v1.json")
    {
        Make("p.ymmp", """{"FilePath":"missing.png","Other":{"FilePath":"file.wav"}}""");
        Make("file.wav", "body");
        await YmmpxV2Writer.WriteAsync(Request, Token);
        using var zip = ZipFile.Open(Request.OutputPath, ZipArchiveMode.Update);
        using var stream = new StreamWriter(zip.CreateEntry(name).Open());
        stream.Write(json);
    }

    [Theory]
    [InlineData("file:///etc/hosts")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://example.org")]
    [InlineData("https://localhost/private")]
    [InlineData("https://127.0.0.1/private")]
    [InlineData("https://user:secret@example.org")]
    [InlineData("https://example.org/download?token=secret")]
    [InlineData("https://example.org/token/xyz")]
    [InlineData("https://example.org/%3ftoken")]
    [InlineData("https://example.org/#access_token")]
    public async Task RejectsUnsafeLocationWithoutLosingBundledFiles(string url)
    {
        await Inject(Valid.Replace("https://example.org/download", url));
        var package = await Read();
        Assert.NotNull(package.Sources.Error);
        Assert.Empty(package.Sources.Links);
        Assert.Single(package.Resources);
    }

    [Theory]
    [InlineData("schemaVersion\":1", "schemaVersion\":2")]
    [InlineData("schemaVersion\":1", "schemaVersion\":1,\"schemaVersion\":1")]
    [InlineData("Material", "Unknown")]
    [InlineData("LinkOnly", "File")]
    [InlineData("/FilePath", "/Other/FilePath")]
    [InlineData("/FilePath", "/missing")]
    [InlineData("AuthorSite", "NiconiCommons")]
    [InlineData("AuthorSite", "GitHubRelease")]
    [InlineData("targets", "unexpected")]
    [InlineData("Unverified", "Unknown")]
    [InlineData("}", "")]
    public async Task RejectsMalformedMetadata(string from, string to)
    {
        await Inject(Valid.Replace(from, to));
        Assert.NotNull((await Read()).Sources.Error);
    }

    [Fact]
    public async Task MissingManifestBytesAreNeverLinks()
    {
        await Inject(Valid);
        using (var zip = ZipFile.Open(Request.OutputPath, ZipArchiveMode.Update))
            zip.GetEntry("resources/file.wav")!.Delete();
        await Assert.ThrowsAsync<InvalidDataException>(Read);
    }

    [Fact]
    public async Task ThousandDependenciesRoundTripAndRejectOverflow()
    {
        Make("p.ymmp", "{}");
        var items = Enumerable.Range(1, 1001).Select(i => new DependencyInfo(Guid.NewGuid(), $"Font {i}",
            DependencyKind.Font, SourceUrl: $"https://example.org/fonts/{i}")).ToArray();
        await Store.SaveCatalogAsync(new(Guid.Empty, items), Token);
        var selected = items.Select(i => new SourceChoice(null, SourceMode.LinkOnly, i.Id, SourceProvider.FontPublisher)).ToArray();
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(selected));
        await Write(selected[..1000]);
        var package = await Read();
        Assert.Equal(1000, package.Sources.Links.Count);
        Assert.Empty(package.Resources);
    }

    [Theory]
    [InlineData("./x.wav")]
    [InlineData("resources/x.wav")]
    public async Task UnselectedAliasOrBundledPathCollisionIsRejected(string other)
    {
        Make("x.wav", "sound");
        Make("p.ymmp", JsonSerializer.Serialize(new[] { new { FilePath = "x.wav" }, new { FilePath = other } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(new SourceChoice("x.wav", SourceMode.File)));
        Assert.False(File.Exists(Request.OutputPath));
    }

    [Fact]
    public async Task FileSequenceCannotBeSingleSparseOrPartiallyExcluded()
    {
        Make("p.ymmp", """{"$type":"YukkuriMovieMaker.Project.Items.VideoItem, YMM","FilePath":"f1.png"}""");
        var file = new SourceChoice("f1.png", SourceMode.File);
        Make("f1.png", "1");
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(file));
        Make("f3.png", "3");
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(file));
        Make("f2.png", "2");
        await Assert.ThrowsAsync<ArgumentException>(() => YmmpxV2Writer.WriteWithSourcesAsync(Request, Store,
            Settings with { ExcludedResources = ["f2.png"] }, [file], _ => true, Token));
        await Write(file);
        Assert.Equal(3, (await Read()).Resources.Count);
    }

    [Theory]
    [InlineData("Unverified", "Unverified, UserChecked")]
    [InlineData("LinkOnly", "linkonly")]
    [InlineData("\"sources\":[", "\"sources\":[null,")]
    [InlineData("\"/FilePath\"", "\"/FilePath\",\"/FilePath\"")]
    [InlineData("\"/FilePath\"", "null")]
    [InlineData("\"/FilePath\"", "\"/Other\"")]
    [InlineData("\"AuthorSite\"", "\"NiconiCommons\",\"commonsId\":\"nc123\"")]
    [InlineData("\"AuthorSite\"", "\"NiconiCommons\",\"commonsId\":\"nc12x\"")]
    public async Task RejectsAmbiguousValues(string from, string to)
    {
        await Inject(Valid.Replace(from, to));
        Assert.NotNull((await Read()).Sources.Error);
    }

    [Fact]
    public async Task RefusesDuplicateIdsAndUnknownEntryVersion()
    {
        var doc = JsonNode.Parse(Valid)!;
        var sources = doc["sources"]!.AsArray();
        sources.Add(sources[0]!.DeepClone());
        await Inject(doc.ToJsonString());
        Assert.NotNull((await Read()).Sources.Error);
        using (var zip = ZipFile.Open(Request.OutputPath, ZipArchiveMode.Update))
        {
            zip.GetEntry("sources.v1.json")!.Delete();
            zip.CreateEntry("sources.v2.json");
        }
        Assert.NotNull((await Read()).Sources.Error);
    }

    [Fact]
    public async Task RejectsOversizeOptionalList()
    {
        await Inject(new string(' ', 1024 * 1024 + 1));
        Assert.NotNull((await Read()).Sources.Error);
    }

    [Fact]
    public async Task RefusesPrivatePointerAndCatalogMismatch()
    {
        Make("face.png", "one");
        var item = await Item("face.png");
        await Store.SaveCatalogAsync(new(Guid.Empty, [item]), Token);
        var choice = new SourceChoice("face.png", SourceMode.LinkOnly, item.Id, SourceProvider.AuthorSite, SourceFields.Identity);
        Make("p.ymmp", """{"C:\\Users\\private":{"FilePath":"face.png"}}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(choice));
        Make("p.ymmp", """{"FilePath":"face.png"}""");
        Make("face.png", "two");
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(choice));
        Assert.False(File.Exists(Request.OutputPath));
    }

    [Fact]
    public async Task WriterRejectsHiddenQueryAndDoesNotPublish()
    {
        Make("p.ymmp", "{}");
        var font = new DependencyInfo(Guid.NewGuid(), "sample", DependencyKind.Font,
            SourceUrl: "https://example.org/font?access_token=private");
        await Store.SaveCatalogAsync(new(Guid.Empty, [font]), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(
            new SourceChoice(null, SourceMode.LinkOnly, font.Id, SourceProvider.FontPublisher)));
        Assert.False(File.Exists(Request.OutputPath));
    }

}
