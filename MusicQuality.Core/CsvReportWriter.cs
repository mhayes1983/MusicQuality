using System.Globalization;
using System.Text;

namespace MusicQuality.Core;

/// <summary>Writes RFC 4180 CSV with only the chosen columns, in a fixed order.</summary>
public static class CsvReportWriter
{
    private sealed record Column(CsvColumns Group, string Header, Func<ScanResult, string> Value);

    private static readonly Column[] Columns =
    [
        new(CsvColumns.Artist, "Artist", r => r.Info.DisplayArtist),
        new(CsvColumns.Song, "Song", r => r.Info.DisplaySong),
        new(CsvColumns.Album, "Album", r => r.Info.Album ?? ""),
        new(CsvColumns.FullPath, "Full Path", r => r.Info.Path),
        new(CsvColumns.AudioDetails, "Format", r => r.Info.Format),
        new(CsvColumns.AudioDetails, "Codec", r => r.Info.Codec),
        new(CsvColumns.AudioDetails, "Lossless", r => r.Info.IsReadable ? (r.Info.IsLossless ? "Yes" : "No") : ""),
        new(CsvColumns.AudioDetails, "Bitrate (kbps)", r => Number(r.Info.BitrateKbps)),
        new(CsvColumns.AudioDetails, "Sample Rate (Hz)", r => Number(r.Info.SampleRateHz)),
        new(CsvColumns.AudioDetails, "Bit Depth", r => Number(r.Info.BitDepth)),
        new(CsvColumns.AudioDetails, "Channels", r => Number(r.Info.Channels)),
        new(CsvColumns.AudioDetails, "Duration", r => r.Info.IsReadable ? FormatDuration(r.Info.Duration) : ""),
        new(CsvColumns.AudioDetails, "Size (MB)", r => (r.Info.SizeBytes / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture)),
        new(CsvColumns.Reasons, "Reasons", r => r.ReasonText),
        new(CsvColumns.Playlists, "Playlists", r => r.PlaylistText),
        new(CsvColumns.BetterCopy, "Better Copy", r => r.BetterCopyText),
        new(CsvColumns.BetterCopy, "Better Copy Path", r => r.BetterCopy?.Info.Path ?? ""),
    ];

    public static void Write(TextWriter writer, IEnumerable<ScanResult> results, CsvColumns columns)
    {
        var chosen = Columns.Where(c => columns.HasFlag(c.Group)).ToArray();
        if (chosen.Length == 0)
            throw new ArgumentException("Choose at least one CSV column.", nameof(columns));

        writer.Write(string.Join(",", chosen.Select(c => Quote(c.Header))));
        writer.Write("\r\n");
        foreach (var result in results)
        {
            writer.Write(string.Join(",", chosen.Select(c => Cell(c.Value(result)))));
            writer.Write("\r\n");
        }
    }

    /// <summary>
    /// Writes UTF-8 with a byte order mark, so Excel reads accented names correctly. The file must not exist yet:
    /// reports never overwrite each other.
    /// </summary>
    public static void WriteFile(string path, IEnumerable<ScanResult> results, CsvColumns columns)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Write(writer, results, columns);
    }

    /// <summary>"m:ss" under an hour, otherwise "h:mm:ss" with the total hours, so long times never wrap.</summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        return duration.TotalHours >= 1
            ? ((int)duration.TotalHours).ToString(CultureInfo.InvariantCulture) + duration.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Quote(string value) =>
        value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    /// <summary>
    /// Tag text comes from downloaded files, and a spreadsheet runs a cell starting with =, +, -, @ (or a tab or
    /// carriage return before one) as a formula. A leading apostrophe makes it plain text.
    /// </summary>
    private static string Defuse(string value) =>
        value.Length > 0 && "=+-@\t\r".Contains(value[0]) ? "'" + value : value;

    private static string Cell(string value) => Quote(Defuse(value));
}
