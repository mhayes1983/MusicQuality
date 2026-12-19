namespace MusicQuality.Core;

/// <summary>Where a Navidrome server is and who to sign in as.</summary>
public sealed record NavidromeConnection(Uri ServerUrl, string Username, string Password)
{
    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"{Username} at {ServerUrl}";
}

/// <summary>A playlist as <c>getPlaylists</c> lists it.</summary>
/// <param name="SongCount">The songs the server counts, including ones whose file it can no longer find.</param>
/// <param name="IsReadOnly">The requester can't change it: it's smart, someone else's, or synced from an .m3u file.</param>
/// <param name="IsSmart">A smart playlist, filled by rules rather than by hand.</param>
public sealed record NavidromePlaylist(
    string Id, string Name, int SongCount, string? Owner = null, bool IsReadOnly = false, bool IsSmart = false, bool IsPublic = false)
{
    /// <summary>True when the playlist belongs to <paramref name="username"/>, or the server didn't say whose it is.</summary>
    public bool IsOwnedBy(string username) => Owner is null || string.Equals(Owner, username, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A playlist and the songs <c>getPlaylist</c> returns for it. The server leaves out songs whose file is missing.</summary>
public sealed record NavidromePlaylistDetail(NavidromePlaylist Playlist, IReadOnlyList<NavidromeSong> Entries);

/// <summary>A song (a Subsonic "child") as the server reports it. Navidrome often sends 0 for a value it doesn't know.</summary>
/// <param name="Path">The file's path on the server, such as <c>/music/Artist/Album/01 - Song.mp3</c>.</param>
/// <param name="Suffix">The file extension without the dot.</param>
/// <param name="Duration">Length in seconds.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Artists">The song's artists one by one (OpenSubsonic <c>artists</c>), main artist first; null when the server doesn't list them.</param>
public sealed record NavidromeSong(
    string Id,
    string? Title = null,
    string? Artist = null,
    string? Album = null,
    string? Path = null,
    string? Suffix = null,
    string? ContentType = null,
    int? BitRate = null,
    int? SamplingRate = null,
    int? BitDepth = null,
    int? ChannelCount = null,
    int? Duration = null,
    long? Size = null,
    IReadOnlyList<string>? Artists = null)
{
    /// <summary>Above this, an .m4a or .wma is taken to be ALAC or WMA Lossless; lossy AAC and WMA stay at or below 320 kbps.</summary>
    private const int LosslessContainerKbps = 400;

    /// <summary>
    /// What the server knows about the song, in the shape a file probe returns. Format and lossless status come from
    /// the suffix. The Subsonic API names no codec, so an .m4a or .wma counts as ALAC or WMA Lossless only when its
    /// bitrate is above any lossy one. Zero values mean unknown and become null, so they're never flagged.
    /// </summary>
    public AudioInfo ToAudioInfo()
    {
        var extension = "." + (Suffix ?? System.IO.Path.GetExtension(Path ?? "")).TrimStart('.');
        var bitrate = Known(BitRate);
        string? codec = null;
        if (bitrate > LosslessContainerKbps)
        {
            codec = extension.ToLowerInvariant() switch
            {
                ".m4a" or ".m4b" or ".mp4" => "ALAC",
                ".wma" => "WMA Lossless",
                _ => null,
            };
        }
        var (format, lossless) = AudioFormats.Classify(extension, codec);

        return new AudioInfo
        {
            Path = !string.IsNullOrWhiteSpace(Path) ? Path : $"{Title ?? Id}{extension}",
            Format = format,
            Codec = codec ?? "",
            IsLossless = lossless,
            BitrateKbps = bitrate,
            SampleRateHz = Known(SamplingRate),
            // Lossy files have no bit depth, and DSD is always 1-bit, so neither reports one.
            BitDepth = lossless && format != "DSD" ? Known(BitDepth) : null,
            Channels = Known(ChannelCount),
            Duration = TimeSpan.FromSeconds(Known(Duration) ?? 0),
            SizeBytes = Size is > 0 and var size ? size : 0,
            Artist = Artist,
            Album = Album,
            Title = Title,
        };
    }

    private static int? Known(int? value) => value is > 0 ? value : null;
}

/// <summary>A playlist named by its Navidrome ID, so a later step can change it.</summary>
public sealed record NavidromePlaylistRef(string Id, string Name);

/// <summary>Where a flagged song came from on a Navidrome server.</summary>
/// <param name="SongId">The server's ID for the song.</param>
/// <param name="Playlists">The scanned playlists the song is in.</param>
public sealed record NavidromeSource(string SongId, IReadOnlyList<NavidromePlaylistRef> Playlists);

/// <summary>A Navidrome call that failed: the server refused it, or didn't answer as a Subsonic server.</summary>
/// <param name="Code">The Subsonic error code, when the server gave one (40 is a wrong username or password).</param>
public sealed class NavidromeException(string message, int? code = null, Exception? inner = null) : Exception(message, inner)
{
    public int? Code { get; } = code;
}

/// <summary>
/// Talks to a Navidrome (Subsonic API) server. Everything here only reads, except
/// <see cref="UpdatePlaylistAsync"/>, which only <see cref="PlaylistUpdater"/> calls.
/// </summary>
public interface INavidromeClient
{
    /// <summary>
    /// Replaces a playlist's songs with <paramref name="songIds"/>, in that order (<c>createPlaylist</c> with
    /// <c>playlistId</c>). Navidrome refuses it for a playlist the user doesn't own.
    /// </summary>
    Task UpdatePlaylistAsync(string playlistId, IReadOnlyList<string> songIds, CancellationToken cancellationToken = default);

    /// <summary>Checks the address and the sign-in. Throws when either is wrong.</summary>
    Task PingAsync(CancellationToken cancellationToken = default);

    /// <summary>The playlists the user can see: their own and other users' public ones.</summary>
    Task<IReadOnlyList<NavidromePlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken = default);

    Task<NavidromePlaylistDetail> GetPlaylistAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Songs matching the query, for finding a better copy of a song.</summary>
    Task<IReadOnlyList<NavidromeSong>> Search3Async(string query, int songCount = 20, CancellationToken cancellationToken = default);
}
