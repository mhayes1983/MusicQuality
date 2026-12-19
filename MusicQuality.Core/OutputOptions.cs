namespace MusicQuality.Core;

[Flags]
public enum CsvColumns
{
    None = 0,
    Artist = 1,
    Song = 2,
    Album = 4,
    FullPath = 8,
    /// <summary>Format, codec, lossless, bitrate, sample rate, bit depth, channels, duration and size.</summary>
    AudioDetails = 16,
    Reasons = 32,
    /// <summary>
    /// The six columns there were before playlists. Saved settings store this name, so it must keep this meaning:
    /// widening it would quietly add columns to choices saved by older versions.
    /// </summary>
    All = Artist | Song | Album | FullPath | AudioDetails | Reasons,
    /// <summary>The playlists a file came from; only playlist scans fill it.</summary>
    Playlists = 64,
    /// <summary>A better copy already in the Navidrome library: its quality and album, and its path. Only Navidrome scans fill it.</summary>
    BetterCopy = 128,
    /// <summary>
    /// What a new install starts with: every column. A choice saved as "Default" (every column at the time) gains new
    /// columns as they're added, which is what it meant.
    /// </summary>
    Default = All | Playlists | BetterCopy,
}

public enum M3uEntryStyle
{
    /// <summary>A standard playlist of full paths, which players can open.</summary>
    FullPath,
    /// <summary>One "Artist - Song" line per file: a list to work from, not a playable playlist.</summary>
    ArtistSong,
}

public sealed record OutputOptions
{
    public bool WriteCsv { get; init; } = true;
    public bool WriteM3u { get; init; }
    public CsvColumns CsvColumns { get; init; } = CsvColumns.Default;
    public M3uEntryStyle M3uStyle { get; init; } = M3uEntryStyle.FullPath;
}
