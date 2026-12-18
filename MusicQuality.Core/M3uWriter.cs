using System.Globalization;
using System.Text;

namespace MusicQuality.Core;

/// <summary>Writes an .m3u8 (UTF-8) list. Unreadable files are left out, because their artist and song aren't known.</summary>
public static class M3uWriter
{
    public static void Write(TextWriter writer, IEnumerable<ScanResult> results, M3uEntryStyle style)
    {
        var readable = results.Where(r => r.Info.IsReadable);
        if (style == M3uEntryStyle.ArtistSong)
        {
            foreach (var result in readable)
                writer.WriteLine(Label(result.Info));
            return;
        }

        writer.WriteLine("#EXTM3U");
        foreach (var result in readable)
        {
            var seconds = ((int)Math.Round(result.Info.Duration.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            writer.WriteLine($"#EXTINF:{seconds},{Label(result.Info)}");
            writer.WriteLine(result.Info.Path);
        }
    }

    public static void WriteFile(string path, IEnumerable<ScanResult> results, M3uEntryStyle style)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Write(writer, results, style);
    }

    private static string Label(AudioInfo info) => $"{OneLine(info.DisplayArtist)} - {OneLine(info.DisplaySong)}";

    private static string OneLine(string value) => value.ReplaceLineEndings(" ");
}
