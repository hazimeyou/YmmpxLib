using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YmmpxLibV2;

/// <summary>One document revision. Guid.Empty denotes a document that has not been created yet.</summary>
public sealed record SharedSnapshot<T>(Guid Revision, T Value);

/// <summary>A cooperating writer already published a different revision. Reload and reconcile explicitly.</summary>
public sealed class SharedDataConflictException() : IOException("Shared data changed. Reload before saving.");

/// <summary>Per-environment JSON storage. Use the same absolute local directory for all cooperating consumers.</summary>
public sealed partial class SharedDataStore
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private readonly string directory;

    /// <summary>Absolute local directory for this store. Do not publish it in package metadata.</summary>
    public string DataDirectory => directory;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private sealed record Document(int SchemaVersion, Guid Revision, JsonElement Value, string Checksum);

    /// <summary>Creates a handle only. No YMM4 installation is detected or modified.</summary>
    public SharedDataStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (!Path.IsPathFullyQualified(dataDirectory))
            throw new ArgumentException("An absolute data directory is required.", nameof(dataDirectory));
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        if (Path.GetDirectoryName(directory) is null)
            throw new ArgumentException("Choose a dedicated data directory.", nameof(dataDirectory));
        if (OperatingSystem.IsWindows()) PackagePathValidator.ValidateWindowsOutput(directory);
    }

    /// <summary>Creates operation-specific writer options. The local store is never a source of package metadata.</summary>
    public YmmpxV2WriteOptions CreateWriteOptions(SharedSettings settings, SharedSettingsOverrides? operation = null,
        IProgress<YmmpxV2WriteProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var effective = settings.Resolve(operation);
        var extensions = effective.ExcludedExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new YmmpxV2WriteOptions
        {
            IncludeProjectUiSettings = effective.IncludeProjectUiSettings,
            ExcludedResources = effective.ExcludedResources,
            Progress = progress,
            ExcludePath = path => !effective.IncludeResources || extensions.Contains(Path.GetExtension(path)),
            Store = this
        };
    }

    internal Func<string, bool> CreatePrivatePathCheck()
    {
        PackageOutputInputGuard.EnsureNoLinks(directory);
        var aliases = PackageOutputInputGuard.CreateAliasMatcher(
            Directory.Exists(directory) ? Directory.EnumerateFiles(directory) : []);
        var prefix = directory + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path => path.StartsWith(prefix, comparison) || aliases(path);
    }

    /// <summary>Reads validated settings, or defaults for an absent document.</summary>
    public Task<SharedSnapshot<SharedSettings>> LoadSettingsAsync(CancellationToken token = default) =>
        AccessAsync("settings.json", new SharedSettings(), null, value => value.Resolve(), token);

    /// <summary>Validates and writes settings only if the supplied revision is still current.</summary>
    public Task<SharedSnapshot<SharedSettings>> SaveSettingsAsync(SharedSnapshot<SharedSettings> snapshot, CancellationToken token = default) =>
        AccessAsync("settings.json", new SharedSettings(), snapshot ?? throw new ArgumentNullException(nameof(snapshot)), value => value.Resolve(), token);

    /// <summary>Reads the environment catalog. Missing data is not inferred from filenames.</summary>
    public Task<SharedSnapshot<IReadOnlyList<DependencyInfo>>> LoadCatalogAsync(CancellationToken token = default) =>
        AccessAsync<IReadOnlyList<DependencyInfo>>("dependencies.json", [], null, ValidateCatalog, token);

    /// <summary>Writes the complete caller-edited catalog with optimistic concurrency control.</summary>
    public Task<SharedSnapshot<IReadOnlyList<DependencyInfo>>> SaveCatalogAsync(
        SharedSnapshot<IReadOnlyList<DependencyInfo>> snapshot, CancellationToken token = default) =>
        AccessAsync<IReadOnlyList<DependencyInfo>>("dependencies.json", [], snapshot ?? throw new ArgumentNullException(nameof(snapshot)), ValidateCatalog, token, CheckSourceChanges);

    private static void CheckSourceChanges(IReadOnlyList<DependencyInfo> previous, IReadOnlyList<DependencyInfo> next)
    {
        var existing = previous.ToDictionary(entry => entry.Id);
        foreach (var item in next)
        {
            if (item.SourceStatus == InformationStatus.UserChecked && existing.TryGetValue(item.Id, out var old) &&
                (old.SourceUrl != item.SourceUrl || old.CommonsId != item.CommonsId))
                throw new ArgumentException("Save a changed source as unverified before reviewing it again.");
        }
    }

    private static IReadOnlyList<DependencyInfo> ValidateCatalog(IReadOnlyList<DependencyInfo> entries)
    {
        var copy = entries.ToArray();
        var ids = new HashSet<Guid>();
        foreach (var entry in copy)
        {
            if (entry is null || !ids.Add(entry.Id))
                throw new ArgumentException("Missing entry or duplicate dependency ID.");
            entry.Validate();
        }
        return copy;
    }

    private async Task<SharedSnapshot<T>> AccessAsync<T>(string name, T defaults, SharedSnapshot<T>? update,
        Func<T, T> validate, CancellationToken token, Action<T, T>? validateChanges = null) where T : class
    {
        token.ThrowIfCancellationRequested();
        PackageOutputInputGuard.EnsureNoLinks(directory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        using var lease = await AcquireAsync(path + ".lock", token).ConfigureAwait(false);
        var guard = new PackageOutputInputGuard(path);
        var backup = new PackageOutputInputGuard(path + ".bak");
        if (!guard.Exists && backup.Exists)
            throw new InvalidDataException("Primary document missing. Inspect its backup before recovery.");

        byte[]? previous = null;
        var current = new SharedSnapshot<T>(Guid.Empty, defaults);
        if (guard.Exists)
        {
            previous = await ReadAsync(path, token).ConfigureAwait(false);
            current = Decode(previous, validate);
        }
        if (update is null) return current;
        if (current.Revision != update.Revision) throw new SharedDataConflictException();
        ArgumentNullException.ThrowIfNull(update.Value);
        var value = validate(update.Value);
        validateChanges?.Invoke(current.Value, value);
        var revision = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToElement(value, Json);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, revision, payload, Checksum(revision, payload)), Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Shared document exceeds size limit.");
        var result = Decode(bytes, validate);
        // A validated copy is published first. Failure here must never move the primary away.
        if (previous is not null)
        {
            if (backup.Exists)
                Decode(await ReadAsync(path + ".bak", token).ConfigureAwait(false), validate);
            await PublishAsync(path + ".bak", backup, previous, token).ConfigureAwait(false);
        }
        await PublishAsync(path, guard, bytes, token).ConfigureAwait(false);
        return result;
    }

    private static async Task<byte[]> ReadAsync(string path, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (input.Length > MaxBytes) throw new InvalidDataException("Shared document exceeds size limit.");
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }

    private static string Checksum(Guid revision, JsonElement payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revision.ToString("N") + payload.GetRawText())));

    private static SharedSnapshot<T> Decode<T>(byte[] bytes, Func<T, T> validate) where T : class
    {
        try
        {
            var doc = JsonSerializer.Deserialize<Document>(bytes, Json);
            if (doc is null || doc.SchemaVersion != 1 || doc.Revision == Guid.Empty ||
                doc.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
                doc.Checksum != Checksum(doc.Revision, doc.Value))
                throw new InvalidDataException("Invalid shared document version, revision or checksum.");
            var value = doc.Value.Deserialize<T>(Json) ?? throw new InvalidDataException("Missing document value.");
            return new(doc.Revision, validate(value));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Malformed shared document. No reset was performed.", ex);
        }
    }

    private static async Task<FileStream> AcquireAsync(string path, CancellationToken token)
    {
        var wait = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            PackageOutputInputGuard.EnsureNoLinks(path);
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (wait.Elapsed < TimeSpan.FromSeconds(5) && (ex.HResult & 0xffff) is 32 or 33 or 11)
            {
                await Task.Delay(20, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task PublishAsync(string path, PackageOutputInputGuard guard, byte[] bytes, CancellationToken token)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        PackageOutputInputGuard? staged = null;
        try
        {
            guard.Validate();
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                staged = new PackageOutputInputGuard(temp);
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            staged.RequireOriginal(temp);
            var replace = guard.Validate();
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, replace);
            staged = null;
        }
        finally { staged?.TryDelete(temp); }
    }
}
