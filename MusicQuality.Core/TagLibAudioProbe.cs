namespace MusicQuality.Core;

/// <summary>Reads files with TagLib#, through a read-only stream, so scanning can never change a file.</summary>
public sealed class TagLibAudioProbe : IAudioProbe
{
    public AudioInfo Probe(string path)
    {
        long size = 0;
        try
        {
            size = new FileInfo(path).Length;
            using var source = new ReadOnlyFile(path);
            using var file = TagLib.File.Create(source, TagLib.ReadStyle.Average);
            var properties = file.Properties;
            var codec = properties?.Codecs.OfType<TagLib.IAudioCodec>().FirstOrDefault()?.Description
                ?? properties?.Description ?? "";
            var (format, lossless) = AudioFormats.Classify(Path.GetExtension(path), codec);
            var tag = file.Tag;

            return new AudioInfo
            {
                Path = path,
                Format = format,
                Codec = codec,
                IsLossless = lossless,
                BitrateKbps = Positive(properties?.AudioBitrate),
                SampleRateHz = Positive(properties?.AudioSampleRate),
                // DSD is always 1-bit at a very high sample rate, so its bit depth says nothing about quality.
                BitDepth = lossless && format != "DSD" ? Positive(properties?.BitsPerSample) : null,
                Channels = Positive(properties?.AudioChannels),
                Duration = properties?.Duration ?? TimeSpan.Zero,
                SizeBytes = size,
                Artist = FirstNonBlank(tag.JoinedPerformers, tag.JoinedAlbumArtists),
                Album = FirstNonBlank(tag.Album),
                Title = FirstNonBlank(tag.Title),
                Damage = file.PossiblyCorrupt ? DamageText(file.CorruptionReasons) : null,
            };
        }
        catch (Exception ex)
        {
            return AudioInfo.Unreadable(path, ex.Message, size);
        }
    }

    private static int? Positive(int? value) => value is > 0 ? value : null;

    private static string DamageText(IEnumerable<string>? reasons)
    {
        var text = string.Join("; ", (reasons ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct());
        return text.Length > 0 ? text : "possibly corrupt";
    }

    private static string? FirstNonBlank(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    /// <summary>Opens the file for reading only, sharing it so players and sync tools can still use it.</summary>
    private sealed class ReadOnlyFile(string path) : TagLib.File.IFileAbstraction, IDisposable
    {
        private FileStream? stream;

        public string Name => path;

        public Stream ReadStream => stream ??= new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        public Stream WriteStream => throw new NotSupportedException("MusicQuality never writes to music files.");

        public void CloseStream(Stream closing)
        {
            closing.Dispose();
            if (ReferenceEquals(closing, stream)) stream = null;
        }

        public void Dispose()
        {
            stream?.Dispose();
            stream = null;
        }
    }
}
