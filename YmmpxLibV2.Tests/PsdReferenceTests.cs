using System.Text.Json.Nodes;
using Xunit;

namespace YmmpxLibV2.Tests;

public sealed class PsdReferenceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WriterAndResolverKeepLayerReferencesWithTheirOwnPsd()
    {
        var root = Directory.CreateTempSubdirectory("ymmpx-psd-").FullName;
        try
        {
            foreach (var folder in new[] { "a", "b" })
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
                await File.WriteAllTextAsync(Path.Combine(root, folder, "face.PSD"), folder, Token);
            }
            const string json = """
                {"Items":[
                  {"FilePath":"a/face.PSD","enablelayersfilepath":"./a/face.PSD","EnableLayers":[1,3],"EnableLayerPaths":["髪/前"]},
                  {"FilePath":"b/face.PSD","EnableLayerPaths":[]},
                  {"FilePath":"a/face.PSD","EnableLayersFilePath":"b/face.PSD","EnableLayers":[]},
                  {"FilePath":"a/face.PSD","EnableLayersFilePath":null,"EnableLayers":[]},
                  {"FilePath":"a/face.PSD","EnableLayersFilePath":"a/face.PSD"},
                  {"FilePath":"a/face.PSD","EnableLayersFilePath":"missing.PSD","EnableLayers":[]}
                ]}
                """;
            var original = Path.Combine(root, "source.ymmp");
            var archive = Path.Combine(root, "package.ymmpx");
            var destination = Path.Combine(root, "out");
            await File.WriteAllTextAsync(original, json, Token);
            await YmmpxV2Writer.WriteAsync(new(original, archive), Token);
            Assert.Equal(json, await File.ReadAllTextAsync(original, Token));
            await using var stream = File.OpenRead(archive);
            await using var session = await YmmpxV2Reader.OpenAsync(stream, Token);
            Assert.Equal(2, session.Package.Resources.Count);
            Check(session.Package.Project.Content, "resources/face.PSD", "resources/face_2.PSD");
            var result = YmmpxProjectReferenceResolver.Resolve(session.Package.Project,
                ProjectResourceReferenceMapper.FromPackage(session.Package), destination, Token);
            Assert.Equal(6, result.ReplacedReferenceCount);
            await YmmpxPackageExtractor.ExtractAsync(session, destination, new() { ProjectOverride = result.Project }, Token);
            var restored = await File.ReadAllTextAsync(Path.Combine(destination, "source.ymmp"), Token);
            Check(restored, Path.Combine(destination, "resources", "face.PSD"), Path.Combine(destination, "resources", "face_2.PSD"));
            Check(session.Package.Project.Content, "resources/face.PSD", "resources/face_2.PSD");

            var excluded = Path.Combine(root, "excluded.ymmpx");
            await YmmpxV2Writer.WriteAsync(new(original, excluded)
            {
                Options = new() { ExcludedResources = ["b/face.PSD"] }
            }, Token);
            await using var excludedStream = File.OpenRead(excluded);
            await using var excludedSession = await YmmpxV2Reader.OpenAsync(excludedStream, Token);
            var excludedItem = JsonNode.Parse(excludedSession.Package.Project.Content)!["Items"]![1]!.AsObject();
            Assert.Equal("b/face.PSD", excludedItem["FilePath"]!.GetValue<string>());
            Assert.False(excludedItem.ContainsKey("EnableLayersFilePath"));
        }
        finally { Directory.Delete(root, true); }

        static void Check(string text, string first, string second)
        {
            var items = JsonNode.Parse(text)!["Items"]!.AsArray();
            Assert.Equal(first, items[0]!["FilePath"]!.GetValue<string>());
            Assert.Equal(first, items[0]!["enablelayersfilepath"]!.GetValue<string>());
            Assert.False(items[0]!.AsObject().ContainsKey("EnableLayersFilePath"));
            Assert.Equal("[1,3]", items[0]!["EnableLayers"]!.ToJsonString());
            Assert.Equal("髪/前", items[0]!["EnableLayerPaths"]![0]!.GetValue<string>());
            Assert.Equal(second, items[1]!["EnableLayersFilePath"]!.GetValue<string>());
            Assert.Equal("b/face.PSD", items[2]!["EnableLayersFilePath"]!.GetValue<string>());
            Assert.True(items[3]!.AsObject().ContainsKey("EnableLayersFilePath"));
            Assert.Null(items[3]!["EnableLayersFilePath"]);
            Assert.Equal("a/face.PSD", items[4]!["EnableLayersFilePath"]!.GetValue<string>());
            Assert.Equal("missing.PSD", items[5]!["EnableLayersFilePath"]!.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("""{"FilePath":"A.psd","EnableLayers":[]}""", true)]
    [InlineData("""{"filepath":"A.psd","enablelayerpaths":[],"EnableLayersFilePath":"alias.psd"}""", true)]
    [InlineData("""{"FilePath":"A.psd"}""", false)]
    [InlineData("""{"FilePath":"image.png","EnableLayers":[]}""", false)]
    [InlineData("""{"FilePath":"unknown.psd","filePath":"A.psd","EnableLayers":[]}""", false)]
    [InlineData("""{"FilePath":null,"filePath":"A.psd","EnableLayers":[]}""", false)]
    public void ResolverUsesOnlyTheFirstFilePath(string json, bool sync)
    {
        var result = YmmpxProjectReferenceResolver.Resolve(new("project.ymmp", json),
            [new("A.psd", "resources/A.psd"), new("alias.psd", "resources/A.psd"), new("image.png", "resources/image.png")],
            Path.GetTempPath(), Token);
        var item = JsonNode.Parse(result.Project.Content)!.AsObject();
        Assert.Equal(1, result.ReplacedReferenceCount);
        if (sync)
            Assert.Equal(Path.Combine(Path.GetTempPath(), "resources", "A.psd"), item["EnableLayersFilePath"]!.GetValue<string>());
        else
            Assert.False(item.ContainsKey("EnableLayersFilePath"));
    }
}
