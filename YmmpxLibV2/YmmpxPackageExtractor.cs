using System.Text;

namespace YmmpxLibV2;

/// <summary>Controls whether extraction may replace an existing output file.</summary>
public enum YmmpxOverwritePolicy
{
    /// <summary>Fail rather than changing an existing file.</summary>
    FailIfExists,
    /// <summary>Replace an existing file only when explicitly requested.</summary>
    Overwrite
}

/// <summary>Options for common package extraction.</summary>
public sealed class YmmpxExtractionOptions
{
    /// <summary>Gets or sets the output overwrite policy. The safe default is <see cref="YmmpxOverwritePolicy.FailIfExists"/>.</summary>
    public YmmpxOverwritePolicy OverwritePolicy { get; init; } = YmmpxOverwritePolicy.FailIfExists;

    /// <summary>Gets or sets an immutable prepared project to write instead of the source package project.</summary>
    public LoadedYmmpxProject? ProjectOverride { get; init; }
}

/// <summary>Extracts a loaded package through a format-independent content provider.</summary>
public static class YmmpxPackageExtractor
{
    /// <summary>Writes project text and resource streams below the destination directory.</summary>
    public static async Task ExtractAsync(
        IYmmpxResourceContentProvider source,
        string destinationDirectory,
        YmmpxExtractionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new YmmpxExtractionOptions();

        var root = Path.GetFullPath(destinationDirectory);
        var project = options.ProjectOverride ?? source.Package.Project;
        var files = new List<PendingFile>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Plan(string relativePath)
        {
            var path = PackageDestinationPathResolver.Resolve(root, relativePath);
            if (!paths.Add(path))
                throw new ArgumentException("Duplicate extraction path.");
            var guard = new PackageOutputInputGuard(path);
            if (Directory.Exists(path) || (guard.Exists && options.OverwritePolicy != YmmpxOverwritePolicy.Overwrite))
                throw new YmmpxExtractionException(YmmpxExtractionError.DestinationExists, $"Destination already exists: {path}");
            if (source is YmmpxPackageSession { InputPath: { } inputPath })
                guard.Protect([inputPath]);
            files.Add(new PendingFile(path, guard));
        }

        var resources = source.Package.Resources.OrderBy(resource => resource.PackagePath, StringComparer.Ordinal).ToArray();
        try
        {
            if (OperatingSystem.IsWindows())
                PackagePathValidator.ValidateWindowsOutput(root);
            foreach (var resource in resources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Plan(resource.PackagePath);
            }
            // Publish the project last so it never points to partially verified resources.
            Plan(ProjectFileNameValidator.Validate(project.OriginalFileName, nameof(project.OriginalFileName)));
            foreach (var path in paths)
                for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                    if (paths.Contains(parent))
                        throw new ArgumentException("A file cannot also be a directory.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new YmmpxExtractionException(YmmpxExtractionError.UnsafePath, "Unsafe or inaccessible extraction path.", ex);
        }

        try
        {
            for (var i = 0; i < resources.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resource = resources[i];
                await using var input = await source.OpenResourceReadAsync(resource, cancellationToken).ConfigureAwait(false);
                await files[i].StageAsync(output => VerifiedCopy.CopyAsync(input, output, resource.Length, resource.Sha256, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }
            await files[^1].StageAsync(async output =>
            {
                await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
                await writer.WriteAsync(project.Content.AsMemory(), cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            foreach (var file in files)
                file.Validate();
            cancellationToken.ThrowIfCancellationRequested();
            // Once publication begins, finish it or roll back. Do not cancel halfway.
            Publish(files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new YmmpxExtractionException(YmmpxExtractionError.ResourceWriteFailed, "Failed to verify or publish extracted files.", ex);
        }
        finally
        {
            foreach (var file in files)
                file.Cleanup();
        }
    }

    private static void Publish(List<PendingFile> files)
    {
        var committed = 0;
        try
        {
            foreach (var file in files)
            {
                file.Commit();
                committed++;
            }
        }
        catch
        {
            for (var i = committed - 1; i >= 0; i--)
                files[i].TryRestore();
            throw;
        }
        foreach (var file in files)
            file.DiscardBackup();
    }

    internal sealed class PendingFile(string path, PackageOutputInputGuard destination)
    {
        private readonly string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        private string? backup;
        private PackageOutputInputGuard? staged;
        private bool published;
        private long length;
        private DateTime modified;

        internal async Task StageAsync(Func<Stream, Task> write, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            destination.Validate();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PackageOutputInputGuard.EnsureNoLinks(path);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            {
                staged = new PackageOutputInputGuard(temporary);
                await write(output).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                length = output.Length;
            }
            modified = File.GetLastWriteTimeUtc(temporary);
        }

        internal void Validate()
        {
            destination.Validate();
            RequireStagedContent(temporary);
        }

        private void RequireStagedContent(string location)
        {
            staged!.RequireOriginal(location);
            var info = new FileInfo(location);
            if (info.Length != length || info.LastWriteTimeUtc != modified)
                throw new IOException("Staged extraction file changed.");
        }

        internal void Commit()
        {
            Validate();
            if (destination.Exists)
            {
                backup = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.bak");
                File.Replace(temporary, path, backup);
            }
            else File.Move(temporary, path);
            published = true;
        }

        internal void TryRestore()
        {
            try
            {
                RequireStagedContent(path);
                if (backup is null) File.Delete(path);
                else
                {
                    destination.RequireUnchanged(backup);
                    File.Move(backup, path, overwrite: true);
                }
            }
            // Preserve the backup if restoration fails and still attempt the other files.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal void Cleanup()
        {
            if (!published) staged?.TryDelete(temporary);
        }

        internal void DiscardBackup()
        {
            if (backup is not null) destination.TryDelete(backup, requireUnchanged: true);
        }
    }
}

/// <summary>Classifies common extraction errors.</summary>
public enum YmmpxExtractionError
{
    /// <summary>The package model contains an unsafe output path.</summary>
    UnsafePath,
    /// <summary>A destination already exists under the safe default policy.</summary>
    DestinationExists,
    /// <summary>Reading or writing a resource failed.</summary>
    ResourceWriteFailed
}

/// <summary>Represents a structured common extraction failure.</summary>
public sealed class YmmpxExtractionException : Exception
{
    /// <summary>Gets the structured failure reason.</summary>
    public YmmpxExtractionError Error { get; }

    /// <summary>Initializes an exception with a reason and message.</summary>
    public YmmpxExtractionException(YmmpxExtractionError error, string message) : base(message) => Error = error;

    /// <summary>Initializes an exception with a reason, message, and cause.</summary>
    public YmmpxExtractionException(YmmpxExtractionError error, string message, Exception innerException) : base(message, innerException) => Error = error;
}
