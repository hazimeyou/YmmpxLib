using System.IO.Compression;

namespace YmmpxLibV2;

/// <summary>Reads supported Format 2.0 packages into the common package session.</summary>
public static class YmmpxV2Reader
{
    /// <summary>Opens a supported v2 package without extracting it.</summary>
    public static async Task<YmmpxPackageSession> OpenAsync(Stream package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var detection = await YmmpxFormatDetector.DetectAsync(package, cancellationToken).ConfigureAwait(false);
        if (detection.Status != YmmpxFormatDetectionStatus.SupportedV2) throw new InvalidDataException("The package is not supported YMMPX Format 2.0.");
        return await OpenDetectedAsync(package, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<YmmpxPackageSession> OpenDetectedAsync(Stream package, CancellationToken cancellationToken)
    {
        package.Seek(0, SeekOrigin.Begin);
        ZipArchive? archive = null;
        try
        {
            archive = new ZipArchive(package, ZipArchiveMode.Read, true);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = PackagePathValidator.ValidateEntry(entry.FullName);
                if (path is not null && !entries.TryAdd(path, entry))
                    throw new InvalidDataException($"Duplicate entry: {path}");
            }
            var manifestEntry = entries.TryGetValue(PackageManifest.FileName, out var value) ? value : throw new InvalidDataException("Manifest is missing.");
            var manifest = PackageManifestSerializer.Deserialize(await ArchiveMetadata.ReadAsync(manifestEntry, 64L * 1024 * 1024, cancellationToken).ConfigureAwait(false));
            var projectPackagePath = manifest.Project?.PackagePath ?? "project.ymmp";
            var projectEntry = entries.TryGetValue(projectPackagePath, out value) ? value : throw new InvalidDataException("Project is missing.");
            var project = await ArchiveMetadata.ReadAsync(projectEntry, LegacyV1Reader.MaxProjectLength, cancellationToken).ConfigureAwait(false);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { YmmpxFormatDescriptor.FileName, PackageManifest.FileName };
            if (!paths.Add(projectPackagePath)) throw new InvalidDataException("Project conflicts with metadata.");
            foreach (var resource in manifest.Resources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!paths.Add(resource.PackagePath) || !entries.TryGetValue(resource.PackagePath, out var zip)
                    || zip.Length != resource.Length)
                    throw new InvalidDataException($"Manifest resource is ambiguous, missing or mismatched: {resource.PackagePath}");
            }
            var loadedProject = new LoadedYmmpxProject(projectEntry.FullName, project)
            {
                OriginalFileName = manifest.Project?.OriginalFileName ?? Path.GetFileName(projectEntry.FullName)
            };
            var sources = await SourceReader.ReadAsync(entries, manifest, project, cancellationToken).ConfigureAwait(false);
            var loaded = new LoadedYmmpxPackage(LoadedYmmpxSourceFormat.V2, loadedProject, manifest.Resources.Select(resource => new LoadedYmmpxResource(resource.PackagePath, resource.FileName, resource.Length, resource.Kind, resource.GroupId) { Sha256 = resource.Sha256 }).ToArray(), [])
            { Sources = sources, ProjectReferences = manifest.Resources.Select(resource => new ProjectResourceReference(resource.PackagePath, resource.PackagePath)).ToArray() };
            var session = new YmmpxPackageSession(loaded, archive, entries, package);
            archive = null;
            return session;
        }
        finally { archive?.Dispose(); }
    }
}
