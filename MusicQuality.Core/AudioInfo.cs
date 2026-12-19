namespace MusicQuality.Core;

/// <summary>What one audio file is, as read from its headers and tags. <see cref="Error"/> is set when it couldn't be read.</summary>
public sealed record AudioInfo
{
    public required string Path { get; init; }
    public string Format { get; init; } = "";
    public string Codec { get; init; } = "";
    public bool IsLossless { get; init; }
    public int? BitrateKbps { get; init; }
    public int? SampleRateHz { get; init; }
    /// <summary>Bits per sample. Only lossless files have one; lossy files leave it null.</summary>
    public int? BitDepth { get; init; }
    public int? Channels { get; init; }
    public TimeSpan Duration { get; init; }
    public long SizeBytes { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? Title { get; init; }
    public string? Error { get; init; }
    /// <summary>Set when the file could be read but TagLib found signs of damage. Its details are still checked as usual.</summary>
    public string? Damage { get; init; }
    /// <summary>Set for a playlist entry whose file isn't on disk. Such a file is never probed, and <see cref="Error"/> says "Not found".</summary>
    public bool IsMissing { get; init; }

    public bool IsReadable => Error is null;

    public string DisplayArtist => string.IsNullOrWhiteSpace(Artist) ? "Unknown Artist" : Artist.Trim();

    /// <summary>The title tag, or the file name when the file isn't tagged.</summary>
    public string DisplaySong => string.IsNullOrWhiteSpace(Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Title.Trim();

    public static AudioInfo Unreadable(string path, string error, long sizeBytes = 0) => new()
    {
        Path = path,
        Format = AudioFormats.Classify(System.IO.Path.GetExtension(path), null).Format,
        SizeBytes = sizeBytes,
        Error = error,
    };

    public static AudioInfo NotFound(string path) => Unreadable(path, "Not found") with { IsMissing = true };
}
