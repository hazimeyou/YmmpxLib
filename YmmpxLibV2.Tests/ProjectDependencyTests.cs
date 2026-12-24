using System.Text.Json;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class ProjectDependencyTests
{
    [Fact]
    public void NestedReferencesKeepTheirOwnersAndDuplicateLocations()
    {
        var result = ProjectDependencies.Scan("""
            {"Items":[{"Tachie":{"$type":"Art, Sample","FilePath":"a.psd"}},
            {"Shape":{"$type":"Shape, Plugin","FilePath":"b.png"}},
            {"VideoEffects":[{"$type":"Mask, Other","FilePath":"b.png"}]},
            {"AudioEffects":[{"FilePath":"a.wav"}],"Font":"Sample Gothic","FontFamily":"sample gothic"}],
            "x/y":{"filePath":"c.mp4"},"Unknown":"c.mp4","FontName":42}
            """);
        Assert.Equal(5, result.Files.Count);
        Assert.Equal("Art, Sample", result.Files[0].OwnerType);
        Assert.Equal("/Items/2/VideoEffects/0/FilePath", result.Files[2].Pointer);
        Assert.Equal("/x~1y/filePath", result.Files[4].Pointer);
        Assert.Equal("Sample Gothic", Assert.Single(result.FontNames));
        Assert.Equal(3, result.TypeHints.Count);
    }

    [Fact]
    public void DuplicatePropertiesAreNotMerged() =>
        Assert.Throws<JsonException>(() => ProjectDependencies.Scan("""{"FilePath":"a","FilePath":"b"}"""));

    [Fact]
    public async Task ExpectedRevisionGuardsTheActualExportSnapshot()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("R9-catalog-").FullName;
        try
        {
            var store = new SharedDataStore(Path.Combine(root, "Data"));
            var item = new DependencyInfo(Guid.NewGuid(), "sample", DependencyKind.Font, SourceUrl: "https://example.org/one");
            var snapshot = await store.SaveCatalogAsync(new(Guid.Empty, [item]), token);
            await store.SaveCatalogAsync(snapshot with { Value = [item with { SourceUrl = "https://example.org/two" }] }, token);
            var request = new YmmpxV2WriteRequest(Path.Combine(root, "input.ymmp"), Path.Combine(root, "output.ymmpx"))
                { SourceCatalogRevision = snapshot.Revision };
            File.WriteAllText(request.ProjectPath, "{}");
            await Assert.ThrowsAsync<SharedDataConflictException>(() => YmmpxV2Writer.WriteWithSourcesAsync(
                request, store, new() { AllowSourceLinks = true }, [new(null, SourceMode.LinkOnly, item.Id, SourceProvider.FontPublisher)],
                _ => throw new InvalidOperationException(), token));
            Assert.False(File.Exists(request.OutputPath));
        }
        finally { Directory.Delete(root, true); }
    }
}
