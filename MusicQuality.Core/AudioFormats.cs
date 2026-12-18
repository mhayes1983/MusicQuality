namespace MusicQuality.Core;

/// <summary>Which files are audio, and whether a file is lossless.</summary>
public static class AudioFormats
{
    private sealed record Known(string Format, bool Lossless);

    private static readonly Dictionary<string, Known> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = new("MP3", false),
        [".mp2"] = new("MP2", false),
        [".m4a"] = new("AAC", false),
        [".m4b"] = new("AAC", false),
        [".aac"] = new("AAC", false),
        [".mp4"] = new("AAC", false),
        [".ogg"] = new("Vorbis", false),
        [".oga"] = new("Vorbis", false),
        [".opus"] = new("Opus", false),
        [".wma"] = new("WMA", false),
        [".mpc"] = new("Musepack", false),
        [".flac"] = new("FLAC", true),
        [".wav"] = new("WAV", true),
        [".aif"] = new("AIFF", true),
        [".aiff"] = new("AIFF", true),
        [".aifc"] = new("AIFF", true),
        [".ape"] = new("APE", true),
        [".wv"] = new("WavPack", true),
        [".dsf"] = new("DSD", true),
    };

    public static IReadOnlyCollection<string> Extensions => ByExtension.Keys;

    public static bool IsAudioFile(string path) => ByExtension.ContainsKey(Path.GetExtension(path));

    /// <summary>
    /// Names the format and says whether it's lossless. The extension gives the default, and the codec
    /// description overrides it where one container holds both kinds: an .m4a can be AAC or ALAC, and a
    /// .wma can be WMA Lossless.
    /// </summary>
    public static (string Format, bool IsLossless) Classify(string extension, string? codecDescription)
    {
        var codec = codecDescription ?? "";
        if (!ByExtension.TryGetValue(extension, out var known))
            known = new(extension.TrimStart('.').ToUpperInvariant(), false);

        if (codec.Contains("alac", StringComparison.OrdinalIgnoreCase))
            return ("ALAC", true);
        if (known.Format == "WMA" && codec.Contains("lossless", StringComparison.OrdinalIgnoreCase))
            return ("WMA Lossless", true);
        return (known.Format, known.Lossless);
    }
}
