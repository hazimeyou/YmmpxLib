using System.Diagnostics;
using System.Security.Cryptography;
using YmmpxLibV2;

if (args is not ["baseline" or "check"])
    throw new ArgumentException("Run at repository root: dotnet run --project tools/ApiContract -c Release -- check");

var root = Directory.GetCurrentDirectory();
var baseline = Path.Combine(root, "docs/v2/api-contract-2.0.0-rc.1.txt");
var v1 = Path.Combine(AppContext.BaseDirectory, "YmmpxLib.dll");
var v2 = Path.Combine(AppContext.BaseDirectory, "YmmpxLibV2.dll");
var release = Path.Combine(root, "YmmpxLibV2/bin/Release/net10.0");
foreach (var dll in new[] { v1, v2 })
    Require(Hash(dll) == Hash(Path.Combine(release, Path.GetFileName(dll))), "Rebuild the tool against the current Release DLLs.");
Require(Hash(v1) == "9D6E0A5F1A6FE096098CE77F2FD7A970A83A5C7F0476844E441F003AAA10FE23", "Unexpected v1 build.");
var current = Surface.Read(v2);
Require(current.Any(r => r.StartsWith("Assembly YmmpxLibV2 2.0.0.0 ", StringComparison.Ordinal)), "Unexpected assembly identity.");
Console.WriteLine($"API: {current.Count(r => r.StartsWith("Type ", StringComparison.Ordinal))} types, {current.Length - 1} type/member rows.");
if (args[0] == "baseline")
{
    File.WriteAllLines(baseline, current);
    Console.WriteLine($"Candidate only. Review changes to {baseline}.");
    return;
}
var expected = File.ReadAllLines(baseline);
if (!current.SequenceEqual(expected))
{
    foreach (var item in expected.Except(current).Take(12)) Console.Error.WriteLine("- " + item);
    foreach (var item in current.Except(expected).Take(12)) Console.Error.WriteLine("+ " + item);
    throw new InvalidOperationException("Public surface changed. Review changes including additions.");
}

var temp = Directory.CreateTempSubdirectory("ymmpx-contract-").FullName;
var probe = Path.Combine(root, "tools/ApiContract/LegacyProbe");
var original = Path.Combine(temp, "before");
var mutated = Path.Combine(temp, "after");
var runtime = Path.Combine(temp, "runtime");
try
{
    BuildFixture(original, false);
    BuildFixture(mutated, true);
    var before = Surface.Read(Path.Combine(original, "LegacyProbe.dll"));
    var after = Surface.Read(Path.Combine(mutated, "LegacyProbe.dll"));
    var run = before.Single(row => row.StartsWith("Method Fixtures.Client.Run ", StringComparison.Ordinal));
    var changed = after.Single(row => row.StartsWith("Method Fixtures.Client.Run ", StringComparison.Ordinal));
    Require(!before.SequenceEqual(after) &&
        before.Any(x => x.Contains("LegacyProbe 1.0.0.0 ")) && after.Any(x => x.Contains("LegacyProbe 7.0.0.0 ")) &&
        before.Any(x => x.Contains("Fixtures.Mode.Off") && x.Contains("Int32 0")) &&
        after.Any(x => x.Contains("Fixtures.Mode.Off") && x.Contains("Int32 2")) &&
        before.Any(x => x.Contains("Fixtures.Client.State ")) && !after.Any(x => x.Contains("Fixtures.Client.State ")) &&
        run.Contains("Public") && changed.Contains("Family") && run.Contains("Int32") && changed.Contains("Int64") &&
        run.Contains("original") && changed.Contains("changed") && run.Contains("ObsoleteAttribute") &&
        !changed.Contains("ObsoleteAttribute"), "Negative fixture changed without detection.");
    Console.WriteLine("PASS real PE negative fixture");

    Directory.CreateDirectory(runtime);
    var compiled = Path.Combine(original, "LegacyProbe.dll");
    var digest = Hash(compiled);
    foreach (var name in new[] { "LegacyProbe.dll", "LegacyProbe.runtimeconfig.json", "LegacyProbe.deps.json" })
        File.Copy(Path.Combine(original, name), Path.Combine(runtime, name));
    File.Copy(v1, Path.Combine(runtime, "YmmpxLib.dll"));
    File.Copy(v2, Path.Combine(runtime, "YmmpxLibV2.dll"));
    Dotnet(runtime, "LegacyProbe.dll");
    Require(Hash(Path.Combine(runtime, "LegacyProbe.dll")) == digest, "Legacy consumer changed.");
    var restored = await Ymmpx.ExtractAsync(Path.Combine(runtime, "old.ymmpx"), Path.Combine(temp, "new-output"));
    Require(restored.Detection.ReaderRoute == YmmpxReaderRoute.LegacyV1 &&
        restored.Resolution.ReplacedReferenceCount == 1, "Legacy route failed.");
    Console.WriteLine("PASS v1-only consumer with both runtime assemblies, no rebuild");

    var archive = Path.Combine(temp, "invalid.ymmpx");
    File.WriteAllText(archive, "invalid");
    var output = Path.Combine(temp, "must-not-exist");
    await Expect<YmmpxFormatException>(() => Ymmpx.ExtractAsync(archive, output),
        ex => ex.Detection.Status == YmmpxFormatDetectionStatus.InvalidArchive);
    await Expect<OperationCanceledException>(() => Ymmpx.DetectAsync(archive, new CancellationToken(true)));
    var project = Path.Combine(temp, "a.ymmp");
    File.WriteAllText(project, "{}");
    var store = new SharedDataStore(Path.Combine(temp, "store"));
    await Expect<OperationCanceledException>(() => Ymmpx.PackAsync(project, output, store, [], _ => false));
    await Expect<IOException>(() => Ymmpx.PackAsync(project, archive, store, [], _ => true));
    Require(!Path.Exists(output) && File.ReadAllText(archive) == "invalid", "Failed call published data.");
    var initial = await store.LoadSettingsAsync();
    await store.SaveSettingsAsync(initial);
    await Expect<SharedDataConflictException>(() => store.SaveSettingsAsync(initial));
    Console.WriteLine("PASS format, cancellation, declined export, collision and stale revision contracts");
}
finally
{
    Directory.Delete(temp, recursive: true);
}

void BuildFixture(string destination, bool negative) =>
    Dotnet(root, "build", probe, "-c", "Release", "-o", destination, "-p:Negative=" + negative,
        "--artifacts-path", destination + "-build", "--verbosity", "quiet");

static void Dotnet(string workingDirectory, params string[] args)
{
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory, UseShellExecute = false };
    foreach (var arg in args) start.ArgumentList.Add(arg);
    using var child = Process.Start(start) ?? throw new IOException("Unable to start dotnet.");
    child.WaitForExit();
    Require(child.ExitCode == 0, "Child failed: " + string.Join(" ", args));
}

static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
static void Require(bool test, string message)
{
    if (!test) throw new InvalidDataException(message);
}
static async Task Expect<T>(Func<Task> action, Func<T, bool>? matches = null) where T : Exception
{
    try { await action(); }
    catch (T ex) when (matches is null || matches(ex)) { return; }
    throw new InvalidDataException($"Expected {typeof(T).Name}.");
}
