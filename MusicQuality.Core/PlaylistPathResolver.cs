namespace MusicQuality.Core;

/// <summary>
/// Turns playlist entries into paths on this PC. Playlists made by a music server list songs by the server's own
/// paths, such as <c>/music/Artist/Album/01 - Song.mp3</c>. For those, the resolver looks for the rest of the path under
/// the folders above the playlist, and once it finds one (<c>/music</c> is <c>Z:\Media\Music</c>) it reuses that for
/// every entry with the same start. Use one instance per scan so what it learns carries across playlists.
/// </summary>
public sealed class PlaylistPathResolver
{
    private readonly List<(string Prefix, string Folder)> mappings = [];

    /// <summary>Learned mappings, server prefix to folder, in the order they were found.</summary>
    public IReadOnlyList<(string Prefix, string Folder)> Mappings => mappings;

    /// <summary>
    /// The path the entry names on this PC, and whether the file is there. When it can't be found, the path is the
    /// best guess: the mapped path when the entry's start is known, otherwise the entry as written.
    /// </summary>
    public string Resolve(string entry, string playlistFolder, out bool exists)
    {
        var normalized = entry.Replace('/', '\\');

        if (IsWindowsRooted(normalized))
            return Checked(Path.GetFullPath(normalized), out exists);

        if (!normalized.StartsWith('\\'))
            return Checked(Path.GetFullPath(Path.Combine(playlistFolder, normalized)), out exists);

        // A path rooted on another system, such as /music/A/B/x.mp3.
        var segments = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            exists = false;
            return entry;
        }

        foreach (var (prefix, folder) in mappings)
        {
            if (StartsWithSegments(segments, prefix, out var rest))
                return Checked(Path.Combine([folder, .. segments[rest..]]), out exists);
        }

        // Try dropping one, then two… leading segments, under each folder above the playlist, nearest first.
        for (var k = 1; k < segments.Length; k++)
        {
            for (var ancestor = new DirectoryInfo(playlistFolder); ancestor is not null; ancestor = ancestor.Parent)
            {
                var candidate = Path.Combine([ancestor.FullName, .. segments[k..]]);
                if (!File.Exists(candidate)) continue;
                mappings.Add(("\\" + string.Join('\\', segments[..k]), ancestor.FullName));
                exists = true;
                return candidate;
            }
        }

        exists = false;
        return entry;
    }

    private static string Checked(string path, out bool exists)
    {
        exists = File.Exists(path);
        return path;
    }

    /// <summary>A drive path (<c>C:\…</c>) or a network path (<c>\\server\share\…</c>).</summary>
    private static bool IsWindowsRooted(string path) =>
        (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\') || path.StartsWith(@"\\", StringComparison.Ordinal);

    private static bool StartsWithSegments(string[] segments, string prefix, out int count)
    {
        var prefixSegments = prefix.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        count = prefixSegments.Length;
        if (count >= segments.Length) return false;
        for (var i = 0; i < count; i++)
        {
            if (!segments[i].Equals(prefixSegments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
}
