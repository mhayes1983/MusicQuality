using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicQuality.Core;

/// <summary>A better copy of a flagged song that is already in the Navidrome library.</summary>
/// <param name="SongId">The server's ID for the better copy.</param>
/// <param name="Info">What the server reports about it.</param>
/// <param name="Choices">How many copies matched; the best is the one named here.</param>
public sealed record BetterCopy(string SongId, AudioInfo Info, int Choices)
{
    /// <summary>The copy's quality in a few words, such as "FLAC 24-bit 96 kHz" or "MP3 320 kbps".</summary>
    public string Quality => DescribeQuality(Info);

    /// <summary>Any song's quality in a few words: format, then bit depth and sample rate if lossless, or bitrate if lossy.</summary>
    public static string DescribeQuality(AudioInfo info)
    {
        var parts = new List<string> { info.Format };
        if (info.IsLossless)
        {
            if (info.BitDepth is { } bits) parts.Add($"{bits.ToString(CultureInfo.InvariantCulture)}-bit");
            if (info.SampleRateHz is { } hz) parts.Add($"{(hz / 1000.0).ToString("0.##", CultureInfo.InvariantCulture)} kHz");
        }
        else if (info.BitrateKbps is { } kbps)
        {
            parts.Add($"{kbps.ToString(CultureInfo.InvariantCulture)} kbps");
        }
        return string.Join(" ", parts);
    }

    /// <summary>The quality, then the album it's on, and how many other copies matched.</summary>
    public string Description =>
        Quality
        + (string.IsNullOrWhiteSpace(Info.Album) ? "" : $" · {Info.Album.Trim()}")
        + (Choices > 1 ? $" · {Choices - 1} more" : "");
}

/// <summary>
/// Finds a better copy of a song in the Navidrome library: the same title and main artist (ignoring "feat." credits,
/// case, punctuation and "&amp;" against "and"), a length within a few seconds, and a quality that passes the scan's
/// own checks. Lossless copies come first, then the highest bitrate, then the closest length. It only reads the server.
/// </summary>
public sealed partial class UpgradeMatcher(INavidromeClient client, QualityCriteria criteria, int durationToleranceSeconds = 3)
{
    /// <summary>How many search results to look through for each song.</summary>
    public const int SearchSize = 100;

    // The checks a candidate must pass. Unreadable and missing don't apply: every candidate is a song the server lists.
    private readonly QualityCriteria quality = criteria with { IncludeUnreadable = false, IncludeMissing = false };

    // Songs with the same title and artist share one search, even across playlists.
    private readonly ConcurrentDictionary<string, Task<IReadOnlyList<NavidromeSong>>> searches = new(StringComparer.Ordinal);

    /// <summary>The best better copy of the song, or null when the library has none. Throws when the search fails.</summary>
    public async Task<BetterCopy?> FindAsync(NavidromeSong song, CancellationToken cancellationToken = default)
    {
        var title = BaseTitle(song.Title ?? "");
        var artist = MainArtist(song);
        var titleKey = Key(title);
        var artistKey = Key(artist);
        if (titleKey.Length == 0) return null; // nothing to match on

        var query = $"{title} {artist}".Trim();
        var search = searches.GetOrAdd(query, q => client.Search3Async(q, SearchSize, cancellationToken));
        IReadOnlyList<NavidromeSong> found;
        try { found = await search; }
        catch
        {
            searches.TryRemove(new(query, search)); // let a later song try again
            throw;
        }

        var matches = found
            .Where(c => c.Id != song.Id)
            .Where(c => Key(BaseTitle(c.Title ?? "")) == titleKey && Key(MainArtist(c)) == artistKey)
            .Where(c => CloseInLength(c, song))
            .Select(c => (Song: c, Info: c.ToAudioInfo()))
            .Where(c => QualityEvaluator.Evaluate(c.Info, quality).Count == 0)
            .OrderByDescending(c => c.Info.IsLossless)
            .ThenByDescending(c => c.Info.BitrateKbps ?? 0)
            .ThenBy(c => LengthGap(c.Song, song))
            .ToList();

        return matches.Count == 0 ? null : new BetterCopy(matches[0].Song.Id, matches[0].Info, matches.Count);
    }

    /// <summary>Lengths agree within the tolerance. An unknown length is never held against a copy.</summary>
    private bool CloseInLength(NavidromeSong candidate, NavidromeSong song) => LengthGap(candidate, song) <= durationToleranceSeconds;

    private static int LengthGap(NavidromeSong a, NavidromeSong b) =>
        a.Duration is > 0 and var x && b.Duration is > 0 and var y ? Math.Abs(x - y) : 0;

    /// <summary>The title without "feat." credits: "Song (feat. X)", "Song [ft. X]" and "Song feat. X" all give "Song".</summary>
    public static string BaseTitle(string title) =>
        TrailingFeat().Replace(BracketedFeat().Replace(title, ""), "").Trim();

    /// <summary>The first artist: the first of the server's artist list, otherwise the artist text up to a separator or "feat.".</summary>
    public static string MainArtist(NavidromeSong song)
    {
        var name = song.Artists is [var first, ..] && !string.IsNullOrWhiteSpace(first) ? first : song.Artist ?? "";
        return ArtistSeparator().Split(name)[0].Trim();
    }

    /// <summary>Lowercase letters and digits only, with "&amp;" read as "and", so punctuation and spacing don't matter.</summary>
    public static string Key(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant().Replace("&", "and", StringComparison.Ordinal))
        {
            if (char.IsLetterOrDigit(c)) builder.Append(c);
        }
        return builder.ToString();
    }

    [GeneratedRegex(@"\s*[\(\[]\s*(feat|ft|featuring)\b[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketedFeat();

    [GeneratedRegex(@"\s+(feat\.|ft\.|featuring)\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingFeat();

    [GeneratedRegex(@"\s*(?:\u2022|;|,|/|\sfeat\.?\s|\sft\.?\s|\sfeaturing\s)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistSeparator();
}
