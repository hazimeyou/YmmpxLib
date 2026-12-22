using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class ResourceRecoveryPlanTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ymmpx-r6-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private string At(string path) => Path.GetFullPath(Path.Combine(root, path));
    private SharedSettings Settings => new() { SearchFolders = [At("pool")] };
    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static DependencyInfo Item(string content) =>
        new(Guid.NewGuid(), "記録", DependencyKind.Material, Length: Encoding.UTF8.GetByteCount(content), Sha256: Hash(content));
    private static LoadedYmmpxProject Project(string json) => new("project.ymmp", json) { OriginalFileName = "original.ymmp" };
    private static LoadedYmmpxProject Simple => Project("""{"FilePath":"missing/file.wav"}""");

    public ResourceRecoveryPlanTests() => Directory.CreateDirectory(At("pool"));
    public void Dispose() => Directory.Delete(root, true);

    private string Asset(string name, string content)
    {
        var path = At("pool/" + name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<ResourceRecoverySelection> One()
    {
        var path = Asset("renamed.wav", "content");
        var result = await ResourceRecoverySearch.FindAsync(Settings, Item("content"), "missing/file.wav", Token);
        return result.Select(path);
    }

    [Fact]
    public async Task BatchSearchSeparatesHashesAndRetainsDuplicateIdentities()
    {
        var a = Asset("a.wav", "one");
        var b = Asset("b.wav", "two");
        var requests = new[] { (Item("one"), "first"), (Item("two"), "second"), (Item("one"), "third"), (Item("bad"), "last") };
        var results = await ResourceRecoverySearch.FindBatchAsync(Settings, requests, Token);
        Assert.Equal(4, results.Count);
        Assert.Equal(a, Assert.Single(results[0].Results[0].Candidates).Path);
        Assert.Equal(b, Assert.Single(results[1].Results[0].Candidates).Path);
        Assert.Equal(a, Assert.Single(results[2].Results[0].Candidates).Path);
        Assert.Empty(results[3].Results[0].Candidates);
        Assert.Throws<ArgumentException>(() => results[0].Select(b));
        var plan = ResourceRecoveryPlan.Create(Project("""[{"FilePath":"first"},{"FilePath":"second"},{"FilePath":"third"}]"""),
            [results[0].Select(a), results[1].Select(b)], Token);
        Assert.Equal("third", JsonNode.Parse(plan.Preview.Content)![2]!["FilePath"]!.GetValue<string>());
        File.WriteAllText(b, "bad");
        await Assert.ThrowsAsync<InvalidDataException>(() => plan.SaveCopyAsync(At("copy.ymmp"), Token));
        Assert.False(File.Exists(At("copy.ymmp")));
        Assert.Equal("one", File.ReadAllText(a));
    }

    [Fact]
    public async Task BatchNeverSharesPrivateOriginalPaths()
    {
        var outside = At("original.wav");
        File.WriteAllText(outside, "abc");
        var batch = new[] { (Item("abc"), outside), (Item("abc"), "missing.wav") };
        var disabled = await ResourceRecoverySearch.FindBatchAsync(Settings, batch, Token);
        Assert.All(disabled, result => Assert.Empty(result.Results[0].Candidates));
        var enabled = await ResourceRecoverySearch.FindBatchAsync(Settings with { CheckOriginalPath = true }, batch, Token);
        Assert.Equal(outside, Assert.Single(enabled[0].Results[0].Candidates).Path);
        Assert.Empty(enabled[1].Results[0].Candidates);
    }

    [Fact]
    public async Task ManifestSelectionRejectsOutsidePathsAndConflictingEntries()
    {
        var path = Asset("new.psd", "art");
        var entry = new PackageManifestResource(null, "x.psd", 3, Hash("art"), "resources/x.psd", ManifestResourceKind.Psd);
        var mapping = new ProjectResourceReference("old.psd", entry.PackagePath);
        var search = await ResourceRecoverySearch.FindAsync(Settings, new PackageManifest([entry]), mapping, Token);
        var project = Project("""{"FilePath":"old.psd","EnableLayerPaths":["mouth"]}""");
        var result = await ResourceRecoveryPlan.Create(project, [search.Select(path)], Token).ApplyAsync(Token);
        Assert.Equal(path, JsonNode.Parse(result.Project.Content)!["EnableLayersFilePath"]!.GetValue<string>());
        var other = new PackageManifestResource(null, "X.psd", 3, Hash("bad"), "resources/X.psd");
        await Assert.ThrowsAsync<ArgumentException>(() => ResourceRecoverySearch.FindAsync(Settings,
            new PackageManifest([entry, other]), mapping, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => ResourceRecoverySearch.FindAsync(Settings,
            new PackageManifest([entry]), mapping with { PackagePath = "../x.psd" }, Token));
    }

    [Fact]
    public async Task DeletedNonRepresentativeFramePreventsPublication()
    {
        var paths = CreateFrames();
        var search = await ResourceRecoverySearch.FindAsync(Settings, Frames(8, 9, 10), Frame, Token);
        var plan = ResourceRecoveryPlan.Create(Video, [search.Select(paths)], Token);
        File.Delete(paths[0]);
        await Assert.ThrowsAsync<FileNotFoundException>(() => plan.SaveCopyAsync(At("new.ymmp"), Token));
        Assert.False(File.Exists(At("new.ymmp")));
        Assert.Equal("j", File.ReadAllText(paths[1]));
    }

    [Fact]
    public async Task MissingFrameAndWrongRepresentativeAreNotComplete()
    {
        Asset("frame8.png", "i");
        Asset("frame9.png", "j");
        var manifest = Frames(8, 9, 10);
        var search = await ResourceRecoverySearch.FindAsync(Settings, manifest, Frame, Token);
        Assert.Empty(search.Results[2].Candidates);
        Assert.Throws<ArgumentException>(() => search.Select(At("pool/frame8.png"), At("pool/frame9.png"), At("pool/frame10.png")));
        await Assert.ThrowsAsync<InvalidDataException>(() => ResourceRecoverySearch.FindAsync(Settings,
            manifest, Frame with { OriginalReference = "old/frame8.png" }, Token));
    }

    [Fact]
    public async Task CancelledBatchDoesNotStartSearch()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ResourceRecoverySearch.FindBatchAsync(Settings, [(Item("a"), "a.wav")], stop.Token));
    }

    [Fact]
    public async Task CatalogSearchSelectionPreviewAndCopyPreserveInputsAndUnselectedData()
    {
        var store = new SharedDataStore(At("Data"));
        await store.SaveSettingsAsync(new(Guid.Empty, Settings), Token);
        await store.SaveCatalogAsync(new(Guid.Empty, [Item("art") with { Kind = DependencyKind.CharacterArt }, Item("audio")]), Token);
        var settings = (await store.LoadSettingsAsync(Token)).Value;
        var catalog = (await store.LoadCatalogAsync(Token)).Value;
        var art = Asset("renamed.psd", "art");
        var sound = Asset("music.wav", "audio");
        var wrong = Asset("face.psd", "bad");
        Asset("other/renamed.psd", "art");
        var project = Project("""
            {"Items":[{"FilePath":"a/face.psd","EnableLayersFilePath":"a/face.psd","EnableLayers":["eye"]},
            {"FilePath":"b/face.psd","EnableLayersFilePath":"b/face.psd","EnableLayers":["mouth"]},
            {"FilePath":"a/face.psd","EnableLayersFilePath":"b/face.psd","EnableLayerPaths":[]},
            {"FilePath":"src.wav"},{"FilePath":"unselected.wav"}],"Unknown":{"Text":"a/face.psd","Count":17}}
            """);
        File.WriteAllText(At("original.ymmp"), project.Content);
        var a = await ResourceRecoverySearch.FindAsync(settings, catalog[0], "a/face.psd", Token);
        var b = await ResourceRecoverySearch.FindAsync(settings, catalog[1], "src.wav", Token);
        Assert.Equal(catalog[0].Id, a.DependencyId);
        Assert.Equal(2, a.Results[0].Candidates.Count);
        Assert.Single(b.Results[0].Candidates);
        Assert.Throws<ArgumentException>(() => a.Select(wrong));
        Assert.Throws<ArgumentException>(() => b.Select());
        Assert.Throws<ArgumentException>(() => ResourceRecoveryPlan.Create(project, [], Token));
        var plan = ResourceRecoveryPlan.Create(project, [a.Select(art), b.Select(sound)], Token);
        Assert.Equal(new ResourceRecoveryChange("a/face.psd", art, 2), plan.Changes[0]);
        Assert.Equal(new ResourceRecoveryChange("src.wav", sound, 1), plan.Changes[1]);
        Assert.False(File.Exists(At("copy.ymmp")));
        var resolved = await plan.ApplyAsync(Token);
        Assert.Equal(3, resolved.ReplacedReferenceCount);
        Assert.Equal("original.ymmp", resolved.Project.OriginalFileName);
        await plan.SaveCopyAsync(At("copy.ymmp"), Token);
        var json = File.ReadAllText(At("copy.ymmp"));
        Assert.Equal(plan.Preview.Content, json);
        var items = JsonNode.Parse(json)!["Items"]!;
        Assert.Equal(art, items[0]!["FilePath"]!.GetValue<string>());
        Assert.Equal(art, items[0]!["EnableLayersFilePath"]!.GetValue<string>());
        Assert.Equal("eye", items[0]!["EnableLayers"]![0]!.GetValue<string>());
        Assert.Equal("b/face.psd", items[1]!["FilePath"]!.GetValue<string>());
        Assert.Equal("b/face.psd", items[2]!["EnableLayersFilePath"]!.GetValue<string>());
        Assert.Equal(sound, items[3]!["FilePath"]!.GetValue<string>());
        Assert.Equal("unselected.wav", items[4]!["FilePath"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(project.Content)!["Unknown"], JsonNode.Parse(json)!["Unknown"]));
        Assert.Equal(project.Content, File.ReadAllText(At("original.ymmp")));
        Assert.Equal("art", File.ReadAllText(art));
        Assert.Equal("audio", File.ReadAllText(sound));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("short")]
    [InlineData(null)]
    public async Task RechecksEvenAfterSuccessfulApply(string? replacement)
    {
        var selection = await One();
        var plan = ResourceRecoveryPlan.Create(Simple, [selection], Token);
        Assert.Equal(1, (await plan.ApplyAsync(Token)).ReplacedReferenceCount);
        if (replacement is null) File.Delete(selection.Destination);
        else File.WriteAllText(selection.Destination, replacement);
        if (replacement is null)
            await Assert.ThrowsAsync<FileNotFoundException>(() => plan.SaveCopyAsync(At("copy.ymmp"), Token));
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => plan.SaveCopyAsync(At("copy.ymmp"), Token));
        Assert.False(File.Exists(At("copy.ymmp")));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task NoOverwriteOnFailureOrCancellation()
    {
        var selection = await One();
        var plan = ResourceRecoveryPlan.Create(Simple, [selection], Token);
        File.WriteAllText(At("original.ymmp"), "keep");
        await Assert.ThrowsAsync<IOException>(() => plan.SaveCopyAsync(At("original.ymmp"), Token));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plan.SaveCopyAsync(At("original.ymmp"), stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plan.ApplyAsync(stop.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => plan.SaveCopyAsync(selection.Destination, Token));
        Assert.Equal("keep", File.ReadAllText(At("original.ymmp")));
        Assert.Equal("content", File.ReadAllText(selection.Destination));
    }

    [Fact]
    public async Task RejectsAmbiguousOrAbsentReferences()
    {
        var first = await One();
        var other = Asset("other.wav", "other");
        var second = await ResourceRecoverySearch.FindAsync(Settings, Item("other"), @"missing\file.wav", Token);
        Assert.Throws<ArgumentException>(() => ResourceRecoveryPlan.Create(Simple, [first, second.Select(other)], Token));
        Assert.Throws<ArgumentException>(() => ResourceRecoveryPlan.Create(Project("""{"EnableLayersFilePath":"missing/file.wav"}"""), [first], Token));
        Assert.Throws<ArgumentException>(() => ResourceRecoveryPlan.Create(Project("""{"FilePath":"file.wav"}"""), [first], Token));
    }

    [Fact]
    public async Task RejectsMissingIdentityAndNonFileDependencies()
    {
        var entry = Item("test");
        foreach (var value in new[] { entry with { Sha256 = null }, entry with { Length = null } })
            await Assert.ThrowsAsync<InvalidDataException>(() => ResourceRecoverySearch.FindAsync(Settings, value, "x", Token));
        foreach (var kind in new[] { DependencyKind.Plugin, DependencyKind.Font })
            await Assert.ThrowsAsync<NotSupportedException>(() => ResourceRecoverySearch.FindAsync(Settings, entry with { Kind = kind }, "x", Token));
    }

    [Fact]
    public async Task SearchScopeIsEnforcedAtSelection()
    {
        var inside = Asset("inside.png", "abc");
        var outside = At("outside.png");
        File.WriteAllText(outside, "abc");
        var search = await ResourceRecoverySearch.FindAsync(Settings, Item("abc"), "x.png", Token);
        Assert.Throws<ArgumentException>(() => search.Select(outside));
        Assert.Equal(inside, search.Select(inside).Destination);
    }

    private static PackageManifest Frames(params int[] numbers) => new(numbers.Select(n =>
        new PackageManifestResource(null, $"frame{n}.png", 1, Hash(((char)('a' + n)).ToString()),
            $"resources/sequence_1/frame{n}.png", ManifestResourceKind.ImageSequence, "group")));
    private static readonly ProjectResourceReference Frame = new("old/frame9.png", "resources/sequence_1/frame9.png");
    private static LoadedYmmpxProject Video => Project("""
        {"$type":"YukkuriMovieMaker.Project.Items.VideoItem, YMM","FilePath":"old/frame9.png"}
        """);
    private string[] CreateFrames() => [Asset("frame8.png", "i"), Asset("frame9.png", "j"), Asset("frame10.png", "k")];

    [Fact]
    public async Task CompleteSequenceKeepsMiddleRepresentativeAndNumericOrder()
    {
        var paths = CreateFrames();
        var search = await ResourceRecoverySearch.FindAsync(Settings, Frames(10, 8, 9), Frame, Token);
        Assert.Equal(1, search.RepresentativeIndex);
        Assert.Equal("frame10.png", search.Results[2].Resource.FileName);
        Assert.Throws<ArgumentException>(() => search.Select(paths[0], paths[1]));
        Assert.Throws<ArgumentException>(() => search.Select(paths.Reverse().ToArray()));
        var selected = search.Select(paths);
        var plan = ResourceRecoveryPlan.Create(Video, [selected], Token);
        var result = await plan.ApplyAsync(Token);
        Assert.Equal(paths[1], JsonNode.Parse(result.Project.Content)!["FilePath"]!.GetValue<string>());
        Assert.Equal(1, result.ReplacedReferenceCount);
        Asset("frame10.png", "x");
        await Assert.ThrowsAsync<InvalidDataException>(() => plan.ApplyAsync(Token));
    }

    [Fact]
    public async Task RejectsIncompleteOrRenamedSequences()
    {
        var paths = CreateFrames();
        File.Move(paths[2], At("pool/frame11.png"));
        var search = await ResourceRecoverySearch.FindAsync(Settings, Frames(8, 9, 10), Frame, Token);
        Assert.Throws<InvalidDataException>(() => search.Select(paths[0], paths[1], At("pool/frame11.png")));
        await Assert.ThrowsAsync<InvalidDataException>(() => ResourceRecoverySearch.FindAsync(Settings, Frames(9, 11), Frame, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => ResourceRecoverySearch.FindAsync(Settings, Frames(9), Frame, Token));
    }

    [Fact]
    public async Task RejectsSplitAndAdditionalFrames()
    {
        var paths = CreateFrames();
        var other = Asset("other/frame10.png", "k");
        var search = await ResourceRecoverySearch.FindAsync(Settings, Frames(8, 9, 10), Frame, Token);
        Assert.Throws<InvalidDataException>(() => search.Select(paths[0], paths[1], other));
        var plan = ResourceRecoveryPlan.Create(Video, [search.Select(paths)], Token);
        Asset("frame11.png", "x");
        await Assert.ThrowsAsync<InvalidDataException>(() => plan.SaveCopyAsync(At("copy.ymmp"), Token));
        Assert.False(File.Exists(At("copy.ymmp")));
    }

    [Fact]
    public async Task NumberedVideoCannotBeTreatedAsAnOrdinaryCatalogImage()
    {
        var paths = CreateFrames();
        var candidate = await ResourceRecoverySearch.FindAsync(Settings, Item("j"), Frame.OriginalReference, Token);
        Assert.Throws<InvalidDataException>(() => ResourceRecoveryPlan.Create(Video, [candidate.Select(paths[1])], Token));
    }
}
