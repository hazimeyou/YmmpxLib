namespace YmmpxLibV2;

/// <summary>Catalog categories are independent of the archive's ManifestResourceKind.</summary>
public enum DependencyKind
{
    /// <summary>General media or other material.</summary>
    Material,
    /// <summary>Character artwork, including layered artwork.</summary>
    CharacterArt,
    /// <summary>A plugin dependency.</summary>
    Plugin,
    /// <summary>A font dependency.</summary>
    Font
}

/// <summary>A user-recorded observation, never a license determination.</summary>
public enum InformationStatus
{
    /// <summary>No confirmation recorded.</summary>
    Unverified,
    /// <summary>Explicitly checked by the person recording this information.</summary>
    UserChecked
}

/// <summary>User-entered redistribution conditions. None of these values authorizes automatic bundling.</summary>
public enum RedistributionStatus
{
    /// <summary>No determination recorded.</summary>
    Unknown,
    /// <summary>The user reports permission subject to the recorded terms.</summary>
    ReportedAllowed,
    /// <summary>The user reports a prohibition.</summary>
    ReportedProhibited
}

/// <summary>Local catalog metadata. Missing optional values mean unknown. Source review is independent of metadata review.</summary>
public sealed record DependencyInfo(
    Guid Id,
    string Name,
    DependencyKind Kind,
    string? Author = null,
    long? Length = null,
    string? Sha256 = null,
    string? Version = null,
    string? SourceUrl = null,
    string? CommonsId = null,
    string? License = null,
    RedistributionStatus Redistribution = RedistributionStatus.Unknown,
    InformationStatus MetadataStatus = InformationStatus.Unverified,
    InformationStatus SourceStatus = InformationStatus.Unverified)
{
    /// <summary>Validates an explicitly chosen URL or Commons work ID without opening or contacting the site.</summary>
    public Uri GetSourcePage(bool useCommons)
    {
        Validate();
        var url = useCommons
            ? CommonsId is null ? null : $"https://commons.nicovideo.jp/works/{CommonsId}"
            : SourceUrl;
        if (url is null) throw new InvalidOperationException("No source page selected.");
        SourceDocument.ValidatePublicUrl(url);
        return new Uri(url, UriKind.Absolute);
    }

    internal void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || !Enum.IsDefined(Kind) ||
            !Enum.IsDefined(Redistribution) || !Enum.IsDefined(MetadataStatus) || !Enum.IsDefined(SourceStatus))
            throw new ArgumentException("Invalid dependency identity or status.");
        foreach (var value in new[] { Name, Author, Version, License, SourceUrl, CommonsId })
            if (value is not null && (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)))
                throw new ArgumentException("Invalid dependency text.");
        if (Length < 0 || Sha256 is not null && (Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Invalid dependency length or SHA-256.");
        if (SourceUrl is not null && (!Uri.TryCreate(SourceUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 ||
            SourceUrl.Any(char.IsWhiteSpace) || SourceUrl.Contains('\\')))
            throw new ArgumentException("Expected an HTTPS source URL without credentials.");
        if (CommonsId is not null && (!CommonsId.StartsWith("nc", StringComparison.Ordinal) ||
            CommonsId.Length == 2 || !CommonsId[2..].All(char.IsAsciiDigit)))
            throw new ArgumentException("Expected an nc work ID.");
        if (SourceStatus == InformationStatus.UserChecked && SourceUrl is null && CommonsId is null)
            throw new ArgumentException("A checked source requires a URL or Commons ID.");
        if (Redistribution != RedistributionStatus.Unknown && License is null)
            throw new ArgumentException("Record the basis for the redistribution status.");
    }
}
