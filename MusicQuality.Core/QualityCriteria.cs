namespace MusicQuality.Core;

/// <summary>What makes a file low quality. A null threshold turns that check off.</summary>
public sealed record QualityCriteria
{
    /// <summary>Flags lossy files below this bitrate. VBR files are judged by their average bitrate.</summary>
    public int? MinBitrateKbps { get; init; }

    /// <summary>Flags every lossy file, whatever its bitrate.</summary>
    public bool FlagAllLossy { get; init; }

    /// <summary>Flags any file, lossy or lossless, below this sample rate.</summary>
    public int? MinSampleRateHz { get; init; }

    /// <summary>Flags lossless files below this bit depth. Lossy files have no bit depth.</summary>
    public int? MinBitDepth { get; init; }

    /// <summary>Lists files that couldn't be read, so they can be checked by hand.</summary>
    public bool IncludeUnreadable { get; init; }

    /// <summary>Lists playlist entries whose file isn't on disk.</summary>
    public bool IncludeMissing { get; init; }

    public bool HasAnyCheck =>
        MinBitrateKbps is not null || FlagAllLossy || MinSampleRateHz is not null || MinBitDepth is not null || IncludeUnreadable || IncludeMissing;
}
