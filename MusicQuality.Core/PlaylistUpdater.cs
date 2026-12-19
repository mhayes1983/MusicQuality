using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MusicQuality.Core;

/// <summary>One flagged song in one playlist, and the better copy to put in its place.</summary>
public sealed record PlaylistSwap(string PlaylistId, string PlaylistName, string OldSongId, AudioInfo Old, BetterCopy New);

/// <summary>Why a playlist can't be changed, or null when it can.</summary>
public sealed record PlaylistCheck(string PlaylistId, string PlaylistName, string? Blocked)
{
    public bool CanChange => Blocked is null;
}

/// <summary>What an update or a restore did to one playlist.</summary>
/// <param name="Swapped">Songs replaced (or, for a restore, the songs the playlist now holds).</param>
/// <param name="Problem">Why it was skipped or failed; null when it was changed and checked.</param>
public sealed record PlaylistOutcome(string PlaylistId, string PlaylistName, int Swapped, string? Problem)
{
    public bool Changed => Problem is null;
}

/// <param name="BackupPath">The backup written before any change; null when nothing needed changing.</param>
public sealed record PlaylistUpdateReport(IReadOnlyList<PlaylistOutcome> Playlists, string? BackupPath)
{
    public IEnumerable<PlaylistOutcome> Changed => Playlists.Where(p => p.Changed);
    public IEnumerable<PlaylistOutcome> NotChanged => Playlists.Where(p => !p.Changed);
}

/// <summary>A playlist's songs as they were before an update.</summary>
public sealed record PlaylistBackupEntry(string Id, string Name, IReadOnlyList<string> SongIds);

/// <summary>Every playlist an update was about to change, saved before it changed any of them.</summary>
public sealed record PlaylistBackup(string Server, string Username, DateTime Created, IReadOnlyList<PlaylistBackupEntry> Playlists)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>
    /// Writes the backup into <paramref name="folder"/> as <c>playlists-yyyyMMdd-HHmmss-{names}.json</c>, with
    /// <c>-2</c>, <c>-3</c>… when taken. An existing file is never replaced. Returns the path.
    /// </summary>
    public string Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var stem = Path.Combine(folder,
            "playlists-" + Created.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + NamesForFile(Playlists));
        for (var n = 1; ; n++)
        {
            var path = n == 1 ? stem + ".json" : $"{stem}-{n.ToString(CultureInfo.InvariantCulture)}.json";
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(JsonSerializer.Serialize(this, Json));
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
                // Taken: try the next name.
            }
        }
    }

    /// <summary>
    /// The playlists' names for a file name: the first, then "+ N more" for the rest. Characters Windows doesn't allow
    /// become "_", and a long name is cut so the path stays short.
    /// </summary>
    public static string NamesForFile(IReadOnlyList<PlaylistBackupEntry> playlists)
    {
        const int MaxName = 60;
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. (playlists.Count == 0 ? "" : playlists[0].Name).Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim();
        if (name.Length > MaxName) name = name[..MaxName].TrimEnd();
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0) name = "playlist";
        return playlists.Count > 1 ? $"{name} + {(playlists.Count - 1).ToString(CultureInfo.InvariantCulture)} more" : name;
    }

    /// <summary>Reads a backup. Throws <see cref="InvalidDataException"/> when the file isn't one.</summary>
    public static PlaylistBackup Load(string path)
    {
        PlaylistBackup? backup;
        try { backup = JsonSerializer.Deserialize<PlaylistBackup>(File.ReadAllText(path), Json); }
        catch (JsonException ex) { throw new InvalidDataException($"{Path.GetFileName(path)} isn't a MusicQuality playlist backup.", ex); }

        if (backup?.Playlists is null || backup.Playlists.Count == 0
            || backup.Playlists.Any(p => p is null || string.IsNullOrEmpty(p.Id) || p.SongIds is null || p.SongIds.Count == 0))
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} isn't a MusicQuality playlist backup, or it's damaged.");
        }
        return backup;
    }
}

/// <summary>
/// Swaps better copies into Navidrome playlists, and puts playlists back from a backup. This is the only code that
/// changes the server. Before any change it saves a backup of every playlist it will touch; it skips playlists the
/// user can't safely change (someone else's, smart, read-only, or holding songs the server can't find, which a
/// rewrite would drop for good); and after each change it reads the playlist back to check it.
/// </summary>
public sealed class PlaylistUpdater(INavidromeClient client, string username, string server)
{
    public static string DefaultBackupFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicQuality", "Backups");

    /// <summary>A swap for each playlist each flagged song with a better copy is in.</summary>
    public static IReadOnlyList<PlaylistSwap> PlanSwaps(IEnumerable<ScanResult> results) =>
    [
        .. from result in results
           where result.Navidrome is not null && result.BetterCopy is not null
           from playlist in result.Navidrome!.Playlists
           orderby playlist.Name, result.Info.DisplayArtist, result.Info.DisplaySong
           select new PlaylistSwap(playlist.Id, playlist.Name, result.Navidrome!.SongId, result.Info, result.BetterCopy!),
    ];

    /// <summary>Whether each playlist in the swaps can be changed, and why not.</summary>
    public async Task<IReadOnlyList<PlaylistCheck>> CheckAsync(IEnumerable<PlaylistSwap> swaps, CancellationToken cancellationToken = default)
    {
        var summaries = await Summaries(cancellationToken);
        var checks = new List<PlaylistCheck>();
        foreach (var (id, name) in swaps.Select(s => (s.PlaylistId, s.PlaylistName)).Distinct())
        {
            var (blocked, _) = await Inspect(id, summaries, cancellationToken);
            checks.Add(new(id, summaries.TryGetValue(id, out var summary) ? summary.Name : name, blocked));
        }
        return checks;
    }

    /// <summary>
    /// Replaces each swap's old song with its better copy, playlist by playlist. Every playlist to change is backed
    /// up into <paramref name="backupFolder"/> first. A playlist that can't be changed is skipped; one whose update
    /// fails or doesn't read back as sent is reported, and the others still go ahead.
    /// </summary>
    public async Task<PlaylistUpdateReport> ApplyAsync(
        IEnumerable<PlaylistSwap> swaps, string backupFolder, DateTime now, CancellationToken cancellationToken = default)
    {
        var summaries = await Summaries(cancellationToken);
        var outcomes = new List<PlaylistOutcome>();
        var changes = new List<(PlaylistBackupEntry Before, IReadOnlyList<string> After, int Swapped)>();

        foreach (var group in swaps.GroupBy(s => s.PlaylistId))
        {
            var name = summaries.TryGetValue(group.Key, out var summary) ? summary.Name : group.First().PlaylistName;
            var (blocked, songs) = await Inspect(group.Key, summaries, cancellationToken);
            if (blocked is not null)
            {
                outcomes.Add(new(group.Key, name, 0, blocked));
                continue;
            }

            var before = songs!.Select(s => s.Id).ToList();
            var (after, swapped) = Replace(before, group.DistinctBy(s => s.OldSongId).ToDictionary(s => s.OldSongId, s => s.New.SongId));
            if (swapped == 0)
            {
                outcomes.Add(new(group.Key, name, 0, "None of these songs is in it any more."));
                continue;
            }
            changes.Add((new(group.Key, name, before), after, swapped));
        }

        if (changes.Count == 0) return new(outcomes, null);

        // Save every original before changing anything.
        var backupPath = new PlaylistBackup(server, username, now, [.. changes.Select(c => c.Before)]).Save(backupFolder);

        foreach (var (before, after, swapped) in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await WriteAsync(before.Id, before.Name, after, swapped, cancellationToken));
        }
        return new(outcomes, backupPath);
    }

    /// <summary>
    /// Puts each playlist in the backup back as it was. Only the user's own playlists can be restored. Anything added
    /// to a playlist since the backup is lost, so the window asks first.
    /// </summary>
    public async Task<PlaylistUpdateReport> RestoreAsync(PlaylistBackup backup, CancellationToken cancellationToken = default)
    {
        var summaries = await Summaries(cancellationToken);
        var outcomes = new List<PlaylistOutcome>();
        foreach (var playlist in backup.Playlists)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!summaries.TryGetValue(playlist.Id, out var summary))
            {
                outcomes.Add(new(playlist.Id, playlist.Name, 0, "It's no longer on the server."));
                continue;
            }
            if (!summary.IsOwnedBy(username))
            {
                outcomes.Add(new(playlist.Id, playlist.Name, 0, $"It belongs to {summary.Owner}."));
                continue;
            }
            outcomes.Add(await WriteAsync(playlist.Id, summary.Name, playlist.SongIds, playlist.SongIds.Count, cancellationToken));
        }
        return new(outcomes, null);
    }

    /// <summary>
    /// The new song list: each old song becomes its better copy, in the same place. When the better copy is already
    /// in the playlist (added by hand, or an earlier duplicate), the old song is just dropped, so it isn't listed twice.
    /// </summary>
    public static (IReadOnlyList<string> After, int Swapped) Replace(IReadOnlyList<string> before, IReadOnlyDictionary<string, string> oldToNew)
    {
        var after = new List<string>(before.Count);
        var swapped = 0;
        foreach (var id in before)
        {
            if (!oldToNew.TryGetValue(id, out var replacement))
            {
                after.Add(id);
                continue;
            }
            swapped++;
            if (!before.Contains(replacement) && !after.Contains(replacement)) after.Add(replacement);
        }
        return (after, swapped);
    }

    private async Task<Dictionary<string, NavidromePlaylist>> Summaries(CancellationToken cancellationToken)
    {
        var summaries = new Dictionary<string, NavidromePlaylist>(StringComparer.Ordinal);
        foreach (var playlist in await client.GetPlaylistsAsync(cancellationToken))
            summaries.TryAdd(playlist.Id, playlist);
        return summaries;
    }

    /// <summary>Why the playlist can't be changed, or its songs when it can.</summary>
    private async Task<(string? Blocked, IReadOnlyList<NavidromeSong>? Songs)> Inspect(
        string id, Dictionary<string, NavidromePlaylist> summaries, CancellationToken cancellationToken)
    {
        if (!summaries.TryGetValue(id, out var summary))
            return ("It's no longer on the server.", null);
        if (!summary.IsOwnedBy(username))
            return ($"It belongs to {summary.Owner}, and you signed in as {username}.", null);
        if (summary.IsSmart)
            return ("It's a smart playlist, filled by its rules.", null);
        if (summary.IsReadOnly)
            return ("Navidrome has it read-only. If it's imported from an .m3u file, turn off Auto-import (Sync) on it in Navidrome first.", null);

        NavidromePlaylistDetail detail;
        try { detail = await client.GetPlaylistAsync(id, cancellationToken); }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return ($"Couldn't read it: {ex.Message}", null);
        }
        // The server leaves songs whose file it can't find out of what it returns; writing the list back would drop them for good.
        if (detail.Entries.Count != detail.Playlist.SongCount)
        {
            var missing = detail.Playlist.SongCount - detail.Entries.Count;
            return ($"It has {missing:N0} song{(missing == 1 ? "" : "s")} the server can't find, which an update would remove for good.", null);
        }
        return (null, detail.Entries);
    }

    /// <summary>Sends the new list, then reads the playlist back to check the server holds exactly that.</summary>
    private async Task<PlaylistOutcome> WriteAsync(string id, string name, IReadOnlyList<string> songIds, int swapped, CancellationToken cancellationToken)
    {
        try
        {
            await client.UpdatePlaylistAsync(id, songIds, cancellationToken);
            var now = await client.GetPlaylistAsync(id, cancellationToken);
            return now.Entries.Select(s => s.Id).SequenceEqual(songIds, StringComparer.Ordinal)
                ? new(id, name, swapped, null)
                : new(id, name, swapped, "It doesn't read back as sent. Check it in Navidrome, and restore it from the backup if needed.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new(id, name, 0, $"The update failed or couldn't be checked: {ex.Message}");
        }
    }
}
