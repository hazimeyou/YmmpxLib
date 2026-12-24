using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace YmmpxLibV2;

/// <summary>Exclusive output choice for one logical resource.</summary>
public enum SourceMode
{
    /// <summary>Include bytes in the manifest.</summary>
    File,
    /// <summary>Only publish the selected source information.</summary>
    LinkOnly,
    /// <summary>Publish neither bytes nor a source record.</summary>
    Exclude
}

/// <summary>Publisher-supplied category, never a claim of authenticity.</summary>
public enum SourceProvider
{
    /// <summary>GitHub release or download page.</summary>
    GitHubRelease,
    /// <summary>Niconi Commons work.</summary>
    NiconiCommons,
    /// <summary>Plugin Portal detail page.</summary>
    PluginPortal,
    /// <summary>Font publisher page.</summary>
    FontPublisher,
    /// <summary>Other author site.</summary>
    AuthorSite
}

/// <summary>Optional catalog fields to disclose, in addition to name, kind and source.</summary>
[Flags]
public enum SourceFields
{
    /// <summary>Only mandatory fields.</summary>
    None = 0,
    /// <summary>Author name.</summary>
    Author = 1,
    /// <summary>Version.</summary>
    Version = 2,
    /// <summary>License and reported redistribution status.</summary>
    License = 4,
    /// <summary>Length and SHA-256, including all frame identities for sequences.</summary>
    Identity = 8
}

/// <summary>Exact project FilePath (null for plugin/font), output mode and optional R5 catalog selection.</summary>
public sealed record SourceChoice(string? Reference, SourceMode Mode, Guid? CatalogId = null,
    SourceProvider? Provider = null, SourceFields Fields = SourceFields.None);

/// <summary>Final project and optional sidecar text for explicit approval before any ZIP is written.</summary>
public sealed record SourcePreview(string ProjectJson, string? SourcesJson, IReadOnlyList<string> IncludedFiles);

/// <summary>Public frame identity. Never a ZIP entry.</summary>
public sealed record SourceFrame(string FileName, long Length, string Sha256);

/// <summary>Untrusted package metadata. SourceStatus and license reports belong to the sender only.</summary>
public sealed record SourceLink(string Id, SourceMode Mode, DependencyKind Kind, string Name, SourceProvider Provider,
    InformationStatus SourceStatus, IReadOnlyList<string> Targets, string? Url = null, string? CommonsId = null,
    string? Author = null, string? Version = null, string? License = null, RedistributionStatus? Redistribution = null,
    long? Length = null, string? Sha256 = null, IReadOnlyList<SourceFrame>? Frames = null);

/// <summary>Validated external dependencies. No entry represents an installed or available resource.</summary>
public sealed class PackageSources
{
    internal static readonly PackageSources Empty = new([], null);
    /// <summary>Link-only dependencies. Empty when absent or invalid.</summary>
    public IReadOnlyList<SourceLink> Links { get; }
    /// <summary>Diagnostic for a rejected optional list. Always check before using Links.</summary>
    public string? Error { get; }

    private readonly Dictionary<string, string> original;
    internal string Reference(string id) => original[id];

    internal PackageSources(SourceLink[] links, string? error, Dictionary<string, string>? bindings = null)
    {
        Links = Array.AsReadOnly(links);
        Error = error;
        original = bindings ?? [];
    }

    /// <summary>Search explicitly configured folders for a link in this list. Never probe sender paths.</summary>
    public async Task<ResourceRecoverySearch> FindAsync(string id, LoadedYmmpxProject project, SharedSettings settings,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var link = Links.Single(l => l.Id == id);
        if (link.Kind is DependencyKind.Font or DependencyKind.Plugin)
            throw new NotSupportedException("Installation state is not part of file recovery.");
        var path = SourceDocument.Bind(link, new(SourceDocument.Paths(project.Content)));
        if (path != original[id]) throw new InvalidDataException("Target differs from packaged project.");
        var resources = SourceDocument.Identities(link, path);
        var index = link.Frames is null ? 0 : Array.FindIndex(resources, r => r.FileName == SourceDocument.Name(path));
        var search = await ResourceRecoverySearch.SearchAsync(settings with { CheckOriginalPath = false },
            path, resources, index, null, cancellationToken).ConfigureAwait(false);
        search.SourceProject = project.Content;
        return search;
    }
}

internal sealed record SourceDocument(int SchemaVersion, IReadOnlyList<SourceLink> Sources)
{
    internal const string Entry = "sources.v1.json";
    internal const int Limit = 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters =
        {
            new ExactEnum<SourceMode>(), new ExactEnum<DependencyKind>(), new ExactEnum<SourceProvider>(),
            new ExactEnum<InformationStatus>(), new ExactEnum<RedistributionStatus>()
        }
    };

    private sealed class ExactEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } name &&
                Enum.TryParse<T>(name, out var value) && Enum.GetName(value) == name)
                return value;
            throw new JsonException("Unknown enum value.");
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Enum.GetName(value) ?? throw new JsonException("Unknown enum value."));
    }

    internal sealed record Target(string Pointer, string Path, bool Video, string? Owner);
    internal static string Name(string path) => Path.GetFileName(path.Replace('\\', '/'));
    internal static string Key(string path) => path.Replace('\\', '/').ToUpperInvariant();

    internal static Target[] Paths(string content, Action<string, string>? observe = null)
    {
        var paths = new List<Target>();
        Visit(JsonNode.Parse(content, documentOptions: new() { AllowDuplicateProperties = false }), "");
        return paths.ToArray();

        void Visit(JsonNode? node, string pointer)
        {
            if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++) Visit(array[i], $"{pointer}/{i}");
            if (node is not JsonObject obj) return;
            string? type = null;
            var video = obj["$type"] is JsonValue t && t.TryGetValue<string>(out type) &&
                type.StartsWith("YukkuriMovieMaker.Project.Items.VideoItem,", StringComparison.Ordinal);
            foreach (var (key, value) in obj)
            {
                if (observe is not null && value is JsonValue text && text.TryGetValue<string>(out var hint) && !string.IsNullOrWhiteSpace(hint))
                    observe(key, hint);
                var child = pointer + "/" + key.Replace("~", "~0").Replace("/", "~1");
                if (key.Equals("FilePath", StringComparison.OrdinalIgnoreCase) &&
                    value is JsonValue v && v.TryGetValue<string>(out var path) && !string.IsNullOrWhiteSpace(path))
                    paths.Add(new(child, path, video, type));
                else Visit(value, child);
            }
        }
    }

    internal sealed class TargetIndex(Target[] paths)
    {
        internal readonly Dictionary<string, Target> Pointers = paths.ToDictionary(p => p.Pointer);
        internal readonly ILookup<string, Target> References = paths.ToLookup(p => Key(p.Path));
    }

    internal static string Bind(SourceLink link, TargetIndex paths)
    {
        var targets = link.Targets.ToHashSet(StringComparer.Ordinal);
        if (targets.Any(p => p is null || p.Contains(':') || p.Contains('\\') || p.Contains("~1~1") ||
            p.Contains("/~1") || p.Any(char.IsControl)))
            throw new InvalidDataException("Unsafe project pointer.");
        var matched = targets.Select(pointer => paths.Pointers.GetValueOrDefault(pointer)
            ?? throw new InvalidDataException("Unknown FilePath pointer.")).ToArray();
        if (matched.Length == 0 || targets.Count != link.Targets.Count)
            throw new InvalidDataException("Missing or repeated FilePath pointer.");
        var path = matched[0].Path;
        if (matched.Any(p => p.Path != path) || paths.References[Key(path)].Count() != matched.Length)
            throw new InvalidDataException("Ambiguous or partial FilePath mapping.");
        if (!Regex.IsMatch(path, @"^[^:\\\p{C}]+$") || path.Split('/').Any(s => s is "" or "." or ".." || s != s.Trim() || s.EndsWith('.')))
            throw new InvalidDataException("Unsafe external project path.");
        PackagePathValidator.NormalizeRelativePath(path, nameof(path));
        if ((link.Sha256 is not null || path.StartsWith("external/", StringComparison.OrdinalIgnoreCase)) &&
            path != $"external/{link.Id}/{Name(path)}")
            throw new InvalidDataException("Recoverable target is not bound to its source ID.");
        var sequence = matched.Any(p => p.Video) && Regex.IsMatch(Name(path), @"[0-9]\.[pP][nN][gG]$");
        if (sequence != (link.Frames is not null))
            throw new InvalidDataException("Sequence metadata does not match the target.");
        return path;
    }

    internal static PackageManifestResource[] Identities(SourceLink link, string path)
    {
        // Transient R6 search keys only. Never added to the archive or its manifest.
        if (link.Frames is null)
        {
            if (link.Length is null || link.Sha256 is null) throw new InvalidDataException("Missing identity.");
            return [new(null, Name(path), link.Length.Value, link.Sha256, $"external/{link.Id}")];
        }
        var frames = link.Frames.Select(f =>
        {
            if (f is null || f.FileName is null || Name(f.FileName) != f.FileName || f.Sha256 is null)
                throw new InvalidDataException("Invalid frame identity.");
            return new PackageManifestResource(null, f.FileName, f.Length, f.Sha256,
                $"external/{link.Id}/{f.FileName}", ManifestResourceKind.ImageSequence, link.Id);
        }).ToArray();
        var primary = frames.FirstOrDefault(f => f.FileName == Name(path))
            ?? throw new InvalidDataException("Missing representative frame.");
        if (!SequenceFrames.Order(frames, path, primary).SequenceEqual(frames) ||
            primary.Length != link.Length || !primary.Sha256.Equals(link.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Sequence order or representative identity mismatch.");
        return frames;
    }

    internal static IEnumerable<string> LinkedPaths(string path, SourceLink link)
    {
        if (link.Frames is null) return [path];
        var prefix = path[..(path.LastIndexOf('/') + 1)];
        return link.Frames.Select(f => prefix + f.FileName);
    }

    internal PackageSources Validate(string project, PackageManifest manifest)
    {
        if (SchemaVersion != 1 || Sources is null || Sources.Count is < 1 or > 1000)
            throw new InvalidDataException("Unsupported source schema or count.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bindings = new Dictionary<string, string>();
        var used = new HashSet<string>();
        var paths = new TargetIndex(Paths(project));
        var bundled = manifest.Resources.Select(r => Key(r.PackagePath)).ToHashSet();
        var result = new List<SourceLink>();
        foreach (var link in Sources)
        {
            if (link is null || link.Id is null || !Regex.IsMatch(link.Id, @"\A[a-zA-Z0-9_-]{1,64}\z") ||
                !ids.Add(link.Id) || link.Mode != SourceMode.LinkOnly || link.Targets is null ||
                !Enum.IsDefined(link.Provider) || (link.Length is null) != (link.Sha256 is null))
                throw new InvalidDataException("Invalid source identifier, mode or fields.");
            new DependencyInfo(Guid.NewGuid(), link.Name, link.Kind, link.Author, link.Length, link.Sha256,
                link.Version, link.Url, link.CommonsId, link.License, link.Redistribution ?? RedistributionStatus.Unknown,
                SourceStatus: link.SourceStatus).Validate();
            foreach (var text in new[] { link.Name, link.Author, link.Version, link.License })
                if (text is not null && (text.Contains('\\') || text.Contains('/') || text.Contains(':')))
                    throw new InvalidDataException("Path-like public metadata.");
            CheckUrl(link);
            if (link.Kind is DependencyKind.Plugin or DependencyKind.Font)
            {
                if (link.Targets.Count != 0 || link.Frames is not null)
                    throw new InvalidDataException("Non-file dependency has project targets.");
            }
            else
            {
                var path = Bind(link, paths);
                bindings.Add(link.Id, path);
                if (link.Frames is not null) Identities(link, path);
                foreach (var member in LinkedPaths(path, link))
                    if (!used.Add(Key(member)) || bundled.Contains(Key(member)) ||
                        (path != member && paths.References.Contains(Key(member))))
                        throw new InvalidDataException("Conflicting linked target.");
            }
            result.Add(link with { Targets = Array.AsReadOnly(link.Targets.ToArray()),
                Frames = link.Frames is null ? null : Array.AsReadOnly(link.Frames.ToArray()) });
        }
        return new(result.ToArray(), null, bindings);
    }

    private static void CheckUrl(SourceLink link)
    {
        var commons = link.Provider == SourceProvider.NiconiCommons;
        if (commons != (link.CommonsId is not null) || (!commons && link.Url is null))
            throw new InvalidDataException("Missing or incompatible provider fields.");
        if (link.Url is not { } url) return;
        ValidatePublicUrl(url);
        var uri = new Uri(url);
        if ((link.Provider == SourceProvider.GitHubRelease &&
                (uri.Host != "github.com" || !Regex.IsMatch(uri.AbsolutePath, @"^/[^/]+/[^/]+/releases(?:/|$)"))) ||
            (commons && url != $"https://commons.nicovideo.jp/works/{link.CommonsId}"))
            throw new InvalidDataException("Unsupported public source URL.");
    }

    internal static void ValidatePublicUrl(string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (!Regex.IsMatch(url, @"\Ahttps://[A-Za-z0-9.-]+(?:/[A-Za-z0-9._~+/-]*)?\z") ||
            uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.') || uri.IsLoopback ||
            uri.Host.EndsWith('.') || uri.Host.EndsWith(".local") || uri.Host.EndsWith(".localhost") ||
            uri.Host.EndsWith(".internal") || uri.Host.Split('.').Any(label => label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-')) ||
            url.Contains("/./") || url.Contains("/../") || url.EndsWith("/..") || url.EndsWith("/.") ||
            Regex.IsMatch(url, @"(?i)(?:/|\.|-|_)(token|secret|password|api[-_]?key|access[-_]?token|auth|credentials)(?:/|\.|-|_|$)|gh[pousr]_|github_pat_"))
            throw new InvalidDataException("Unsupported public source URL.");
    }
}
