namespace MusicQuality.Core;

/// <summary>A file that fell short, and why.</summary>
/// <param name="Playlists">The playlists the file is in, when the scan read playlists.</param>
/// <param name="Navidrome">The song's and its playlists' Navidrome IDs, when the scan read a Navidrome server.</param>
/// <param name="BetterCopy">The best copy of the song already in the Navidrome library that passes the checks, when one was looked for and found.</param>
public sealed record ScanResult(
    AudioInfo Info,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string>? Playlists = null,
    NavidromeSource? Navidrome = null,
    BetterCopy? BetterCopy = null)
{
    public string ReasonText => string.Join("; ", Reasons);

    public string PlaylistText => Playlists is null ? "" : string.Join("; ", Playlists);

    public string BetterCopyText => BetterCopy?.Description ?? "";
}

/// <param name="Missing">Playlist entries whose file isn't on disk.</param>
public readonly record struct ScanProgress(int Found, int Scanned, int Flagged, int Unreadable, bool ListingDone, int Missing = 0);

/// <param name="SkippedFolders">Folders that couldn't be opened, so their files weren't checked.</param>
/// <param name="Missing">Playlist entries whose file isn't on disk; they aren't counted as unreadable.</param>
/// <param name="SkippedPlaylists">Playlists that couldn't be read, so their songs weren't checked.</param>
public sealed record ScanSummary(
    IReadOnlyList<ScanResult> Flagged, int Scanned, int Unreadable, bool Cancelled, TimeSpan Elapsed, IReadOnlyList<string> SkippedFolders,
    int Missing = 0, IReadOnlyList<string>? SkippedPlaylists = null)
{
    public IReadOnlyList<string> SkippedPlaylists { get; init; } = SkippedPlaylists ?? [];

    /// <summary>
    /// For a Navidrome scan, each playlist that counts songs the server left out because it can't find their file,
    /// and how many. Their total is <see cref="Missing"/>.
    /// </summary>
    public IReadOnlyList<PlaylistShortfall> MissingByPlaylist { get; init; } = [];

    /// <summary>For a Navidrome scan that looked for better copies, how many flagged songs have one in the library.</summary>
    public int BetterCopies { get; init; }

    /// <summary>Flagged songs whose better-copy search failed, so whether they have one isn't known.</summary>
    public int BetterCopySearchFailures { get; init; }
}

/// <summary>A playlist that counts more songs than the server returned for it.</summary>
public sealed record PlaylistShortfall(string Playlist, int Missing);
