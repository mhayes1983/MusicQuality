using System.Text;

namespace MusicQuality.Core;

/// <summary>Reads the song entries of an .m3u or .m3u8 playlist. Playlists are only ever read.</summary>
public static class PlaylistReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Windows-1252, what older .m3u files written on Windows use. It differs from Latin-1 in 0x80–0x9F, which hold
    /// ’ – … and other punctuation common in song titles. Taken from the provider directly, so nothing is registered
    /// process-wide.
    /// </summary>
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    public static bool IsPlaylistFile(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".m3u", StringComparison.OrdinalIgnoreCase) || extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The entries as written in the playlist, in order: comment lines (<c>#EXTM3U</c>, <c>#EXTINF</c>…), blank lines
    /// and web addresses are left out, and <c>file:</c> URIs become paths. Paths aren't resolved here.
    /// </summary>
    public static IReadOnlyList<string> ReadEntries(string playlistPath) => ParseEntries(Decode(File.ReadAllBytes(playlistPath)));

    public static IReadOnlyList<string> ParseEntries(string text)
    {
        var entries = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile)
                    entries.Add(uri.LocalPath);
                continue;
            }
            if (line.Contains("://", StringComparison.Ordinal)) continue; // http, https, rtsp…: not a file
            entries.Add(line);
        }
        return entries;
    }

    /// <summary>UTF-8 (with or without a BOM) when the bytes are valid UTF-8, otherwise Windows-1252, as older ANSI .m3u files are.</summary>
    public static string Decode(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        try { return StrictUtf8.GetString(span); }
        catch (DecoderFallbackException) { return Windows1252.GetString(span); }
    }
}
