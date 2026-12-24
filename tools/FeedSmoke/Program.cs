using System.Diagnostics;
using System.Text.Json;
using YmmpxLibV2;

// Runs in a fresh external project. Everything, including the 32 MiB input, is synthetic.
var root = Directory.CreateTempSubdirectory("ymmpx-feed-smoke-").FullName;
string At(string name) => Path.Combine(root, name);
try
{
    Require(YmmpxLib.YmmpxLibraryInfo.AssemblyVersion == new Version(1, 1, 0, 0), "v1 identity");
    var legacy = At("legacy.ymmp");
    File.WriteAllText(legacy, """{"FilePath":"sample.wav"}""");
    File.WriteAllText(At("sample.wav"), "sound");
    await YmmpxLib.YmmpxPackageService.CreatePackageAsync(legacy, At("legacy.ymmpx"));
    var old = await Ymmpx.ExtractAsync(At("legacy.ymmpx"), At("legacy-out"));
    Require(old.Detection.ReaderRoute == YmmpxReaderRoute.LegacyV1 && !old.NeedsReview &&
        old.Resolution.ReplacedReferenceCount == 1, "v1 package via unified API");

    var sender = Ymmpx.OpenStore(At("A/user/plugin"));
    var peer = Ymmpx.OpenStore(At("A/user/plugin"));
    var receiver = Ymmpx.OpenStore(At("B/user/plugin"));
    var initial = await sender.LoadSettingsAsync();
    await RaceAsync(async i =>
    {
        var options = initial.Value with { AllowSourceLinks = true, IncludeProjectUiSettings = i == 0 };
        await (i == 0 ? sender : peer).SaveSettingsAsync(initial with { Value = options });
    });
    var settings = await peer.LoadSettingsAsync();
    Require(settings.Value.AllowSourceLinks && !(await receiver.LoadSettingsAsync()).Value.AllowSourceLinks,
        "settings must be local to the selected environment");

    const string sourceName = "external.wav";
    const string sourceUrl = "https://example.org/source";
    File.WriteAllText(At(sourceName), "correct");
    var identity = await ResourceIdentity.CreateAsync(At(sourceName));
    var entry = new DependencyInfo(Guid.NewGuid(), sourceName, DependencyKind.Material, Author: "author",
        SourceUrl: sourceUrl, License: "sample", Sha256: identity.Sha256, Length: identity.Length);
    var empty = await sender.LoadCatalogAsync();
    await RaceAsync(async i => await (i == 0 ? sender : peer).SaveCatalogAsync(empty with
    {
        Value = [entry with { Version = i == 0 ? "A" : "B" }]
    }));
    Require((await peer.LoadCatalogAsync()).Value.Single().Id == entry.Id &&
        (await receiver.LoadCatalogAsync()).Value.Count == 0, "catalog isolation");
    Console.WriteLine("PASS settings and catalog conflict detection, environment isolation");

    var original = At("link.ymmp");
    File.WriteAllText(original, """{"FilePath":"external.wav"}""");
    var archive = At("link.ymmpx");
    var choice = new SourceChoice(sourceName, SourceMode.LinkOnly, entry.Id, SourceProvider.AuthorSite,
        SourceFields.Identity | SourceFields.Author | SourceFields.License);
    await Ymmpx.PackAsync(original, archive, sender, [choice],
        preview => preview.IncludedFiles.Count == 0 && preview.SourcesJson?.Contains(sourceUrl) == true);
    var info = await Ymmpx.InspectAsync(archive);
    Require(info.Resources.Count == 0 && info.Sources.Links.Count == 1, "link-only export");
    var result = await Ymmpx.ExtractAsync(archive, At("received"));
    var link = result.Package.Sources.Links.Single();
    Require(result.NeedsReview && result.Package.Sources.Error is null && link.Url == sourceUrl &&
        link.License == "sample" && link.Author == "author" && link.SourceStatus == InformationStatus.Unverified,
        "unverified external records require review");
    var before = File.ReadAllText(result.ProjectFilePath);
    var folder = Directory.CreateDirectory(At("B/search")).FullName;
    var local = Path.Combine(folder, sourceName);
    File.Copy(At(sourceName), local);
    var receiverSettings = await receiver.LoadSettingsAsync();
    var configured = await receiver.SaveSettingsAsync(receiverSettings with
    {
        Value = receiverSettings.Value with { SearchFolders = [folder] }
    });
    var project = result.Resolution.Project;
    var search = await result.Package.Sources.FindAsync(link.Id, project, configured.Value);
    Require(search.Results.Single().Candidates.Single().Path == local, "local candidate");
    var selected = ResourceRecoveryPlan.Create(project, [search.Select(local)]);
    var copy = At("received/relinked.ymmp");
    Require(selected.Changes.Single().Destination == local && !File.Exists(copy), "explicit preview");
    File.WriteAllText(local, "changed");
    await ThrowsAsync<InvalidDataException>(() => selected.SaveCopyAsync(copy));
    Require(!File.Exists(copy), "stale selection must not publish");
    File.WriteAllText(local, "correct");
    await selected.SaveCopyAsync(copy);
    using var json = JsonDocument.Parse(File.ReadAllText(copy));
    Require(json.RootElement.GetProperty("FilePath").GetString() == local &&
        File.ReadAllText(result.ProjectFilePath) == before, "relinked copy preserves the original");
    Console.WriteLine("PASS external link, review, explicit selection, hash revalidation and relink");

    var large = At("large.wav");
    using (var output = File.Create(large))
    {
        var chunk = new byte[1024 * 1024];
        var random = new Random(42);
        for (var i = 0; i < 32; i++)
        {
            random.NextBytes(chunk);
            output.Write(chunk);
        }
    }
    var scene = At("large.ymmp");
    File.WriteAllText(scene, """{"FilePath":"large.wav"}""");
    var target = At("large.ymmpx");
    File.WriteAllText(target, "preserve");
    using var cancellation = new CancellationTokenSource();
    var progress = new Listener();
    var request = new YmmpxV2WriteRequest(scene, target, Overwrite: true)
    {
        Options = sender.CreateWriteOptions(settings.Value, progress: progress)
    };
    progress.CancelAtFinalization = cancellation;
    await ThrowsAsync<OperationCanceledException>(() => YmmpxV2Writer.WriteAsync(request, cancellation.Token));
    Require(File.ReadAllText(target) == "preserve" && progress.Last == YmmpxV2WriteStage.Finalizing,
        "late cancellation preserves existing output");
    progress.CancelAtFinalization = null;
    var timer = Stopwatch.StartNew();
    await YmmpxV2Writer.WriteAsync(request);
    var pack = timer.ElapsedMilliseconds;
    timer.Restart();
    var extracted = await Ymmpx.ExtractAsync(target, At("large-out"));
    var unpack = timer.ElapsedMilliseconds;
    var resource = extracted.Package.Resources.Single();
    var restored = await ResourceIdentity.CreateAsync(At("large-out/" + resource.PackagePath));
    Require(progress.Last == YmmpxV2WriteStage.Completed && !extracted.NeedsReview &&
        restored.Length == 32 * 1024 * 1024 && restored.Sha256 == (await ResourceIdentity.CreateAsync(large)).Sha256,
        "32 MiB round trip");
    Console.WriteLine($"PASS cancellation, progress, 32 MiB SHA-256 round trip. Pack {pack} ms, extract {unpack} ms.");
}
finally
{
    Directory.Delete(root, recursive: true);
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static async Task RaceAsync(Func<int, Task> save)
{
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task<bool> Attempt(int i)
    {
        await start.Task;
        try { await save(i); return true; }
        catch (SharedDataConflictException) { return false; }
    }
    var both = Task.WhenAll(Attempt(0), Attempt(1));
    start.SetResult();
    Require((await both).Count(saved => saved) == 1, "exactly one concurrent writer must succeed");
}

internal sealed class Listener : IProgress<YmmpxV2WriteProgress>
{
    public CancellationTokenSource? CancelAtFinalization { get; set; }
    public YmmpxV2WriteStage Last { get; private set; }
    public void Report(YmmpxV2WriteProgress update)
    {
        Last = update.Stage;
        if (Last == YmmpxV2WriteStage.Finalizing) CancelAtFinalization?.Cancel();
    }
}
