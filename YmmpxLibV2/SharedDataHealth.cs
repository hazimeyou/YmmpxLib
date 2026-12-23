namespace YmmpxLibV2;

/// <summary>Document managed under the environment-specific store.</summary>
public enum SharedDocumentKind
{
    /// <summary>Common settings.</summary>
    Settings,
    /// <summary>Local dependency catalog.</summary>
    Catalog
}

/// <summary>Integrity state. Access failures are reported as exceptions, never as missing data.</summary>
public enum SharedFileState
{
    /// <summary>File is absent.</summary>
    Missing,
    /// <summary>Schema, checksum and domain validation succeeded.</summary>
    Valid,
    /// <summary>File is corrupt or unsupported.</summary>
    Invalid
}

/// <summary>Integrity of both files under a single document lock. Only a valid backup has a revision.</summary>
public sealed record SharedDocumentHealth(SharedFileState Primary, SharedFileState Backup, Guid? BackupRevision);

public sealed partial class SharedDataStore
{
    /// <summary>Checks primary and backup without replacing either file.</summary>
    public Task<SharedDocumentHealth> InspectAsync(SharedDocumentKind kind, CancellationToken token = default) =>
        CheckAsync(kind, null, token);

    /// <summary>Restores only an absent primary from the reviewed, still valid backup. Never overwrites a file.</summary>
    public async Task RestoreMissingAsync(SharedDocumentKind kind, Guid expectedBackupRevision, CancellationToken token = default)
    {
        if (expectedBackupRevision == Guid.Empty) throw new ArgumentException("Expected a backup revision.");
        await CheckAsync(kind, expectedBackupRevision, token).ConfigureAwait(false);
    }

    private Task<SharedDocumentHealth> CheckAsync(SharedDocumentKind kind, Guid? restore, CancellationToken token) =>
        kind switch
        {
            SharedDocumentKind.Settings => CheckAsync<SharedSettings>("settings.json", v => v.Resolve(), restore, token),
            SharedDocumentKind.Catalog => CheckAsync<IReadOnlyList<DependencyInfo>>("dependencies.json", ValidateCatalog, restore, token),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    private async Task<SharedDocumentHealth> CheckAsync<T>(string name, Func<T, T> validate,
        Guid? restore, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        PackageOutputInputGuard.EnsureNoLinks(directory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        using var lease = await AcquireAsync(path + ".lock", token).ConfigureAwait(false);
        var guard = new PackageOutputInputGuard(path);
        var backup = new PackageOutputInputGuard(path + ".bak");
        var primary = guard.Exists ? SharedFileState.Valid : SharedFileState.Missing;
        var state = backup.Exists ? SharedFileState.Valid : SharedFileState.Missing;
        Guid? revision = null;
        byte[]? bytes = null;
        if (guard.Exists)
        {
            try { Decode(await ReadAsync(path, token).ConfigureAwait(false), validate); }
            catch (InvalidDataException) { primary = SharedFileState.Invalid; }
        }
        if (backup.Exists)
        {
            try
            {
                bytes = await ReadAsync(path + ".bak", token).ConfigureAwait(false);
                revision = Decode(bytes, validate).Revision;
            }
            catch (InvalidDataException) { state = SharedFileState.Invalid; }
        }
        if (restore.HasValue)
        {
            if (guard.Exists || revision != restore || bytes is null) throw new SharedDataConflictException();
            backup.RequireOriginal(path + ".bak");
            await PublishAsync(path, guard, bytes, token).ConfigureAwait(false);
            primary = SharedFileState.Valid;
        }
        return new(primary, state, revision);
    }
}
