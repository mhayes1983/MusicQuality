using System.Collections.Concurrent;
using System.Diagnostics;

namespace MusicQuality.Core;

/// <summary>Finds the audio files under a folder, or in playlists, and checks each one. One bad file never stops a scan.</summary>
public sealed class LibraryScanner(IAudioProbe probe, int maxParallelism = 4)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>A file to check, the playlists it came from (none for a folder scan), and whether it's on disk.</summary>
    private sealed record Item(string Path, List<string>? Playlists, bool Exists)
    {
        /// <summary>What a server already said about the song; when set, the file isn't probed.</summary>
        public AudioInfo? Known { get; init; }

        /// <summary>The song's and its playlists' Navidrome IDs, for a Navidrome scan.</summary>
        public string? SongId { get; init; }
        public NavidromeSong? Song { get; init; }
        public List<NavidromePlaylistRef>? PlaylistRefs { get; init; }
    }

    /// <summary>Counts shared by the listing and checking phases, and the progress reports made from them.</summary>
    private sealed class Tally(IProgress<ScanProgress>? progress)
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly object reportLock = new();
        private TimeSpan lastReport;
        public int Found, Scanned, Flagged, Unreadable, Missing, BetterCopies, SearchFailures;
        public bool ListingDone;

        public TimeSpan Elapsed => clock.Elapsed;

        public void Report(bool force)
        {
            if (progress is null) return;
            lock (reportLock)
            {
                if (!force && clock.Elapsed - lastReport < ReportEvery) return;
                lastReport = clock.Elapsed;
                progress.Report(new(Volatile.Read(ref Found), Volatile.Read(ref Scanned), Volatile.Read(ref Flagged),
                    Volatile.Read(ref Unreadable), Volatile.Read(ref ListingDone), Volatile.Read(ref Missing)));
            }
        }
    }

    public async Task<ScanSummary> ScanAsync(
        string root,
        QualityCriteria criteria,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Folder not found: {root}");

        var skippedFolders = new List<string>();
        var summary = await RunAsync(tally =>
        {
            var list = new List<Item>();
            foreach (var file in ListFiles(root, skippedFolders))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!AudioFormats.IsAudioFile(file)) continue;
                list.Add(new(file, null, Exists: true));
                Interlocked.Increment(ref tally.Found);
                tally.Report(false);
            }
            return Task.FromResult(list);
        }, criteria, progress, cancellationToken);

        lock (skippedFolders)
            return summary with { SkippedFolders = [.. skippedFolders] };
    }

    /// <summary>
    /// Checks the songs in the given .m3u/.m3u8 playlists. A song in several playlists is checked once and lists them
    /// all. An entry whose file isn't on disk isn't probed: it's counted as missing, and listed as "Not found" when
    /// <see cref="QualityCriteria.IncludeMissing"/> is on. A playlist that can't be read is skipped and named.
    /// </summary>
    public async Task<ScanSummary> ScanPlaylistsAsync(
        IReadOnlyList<string> playlists,
        QualityCriteria criteria,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var skippedPlaylists = new List<string>();
        var summary = await RunAsync(tally =>
        {
            var resolver = new PlaylistPathResolver();

            // First pass: read and resolve every entry, so the resolver learns where the server's paths live.
            var entries = new List<PlaylistEntry>();
            foreach (var playlist in playlists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<string> lines;
                try { lines = PlaylistReader.ReadEntries(playlist); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    skippedPlaylists.Add(playlist);
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(playlist);
                var playlistFolder = Path.GetDirectoryName(Path.GetFullPath(playlist)) ?? "";
                foreach (var line in lines)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var path = Resolve(resolver, line, playlistFolder, out var exists);
                    entries.Add(new(name, line, playlistFolder, path, exists));
                    Interlocked.Increment(ref tally.Found); // entries read so far; set to the real count below
                    tally.Report(false);
                }
            }

            // Second pass: a missing song listed before the first found one came back as written ("/music/…"); now
            // that the mapping is known, give it the path it would have here, so it reads right and isn't listed twice.
            if (resolver.Mappings.Count > 0)
            {
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Exists || entry.Path != entry.Line) continue;
                    entry.Path = Resolve(resolver, entry.Line, entry.PlaylistFolder, out var exists);
                    entry.Exists = exists;
                }
            }

            // Merge: a song in several playlists is checked once and names them all.
            var byPath = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            var order = new List<Item>();
            foreach (var entry in entries)
            {
                if (!AudioFormats.IsAudioFile(entry.Path)) continue;
                if (byPath.TryGetValue(entry.Path, out var known))
                {
                    if (!known.Playlists!.Contains(entry.Playlist)) known.Playlists.Add(entry.Playlist);
                    continue;
                }
                var item = new Item(entry.Path, [entry.Playlist], entry.Exists);
                byPath.Add(entry.Path, item);
                order.Add(item);
            }
            Volatile.Write(ref tally.Found, order.Count(i => i.Exists));
            Volatile.Write(ref tally.Missing, order.Count(i => !i.Exists));
            return Task.FromResult(order);
        }, criteria, progress, cancellationToken);

        return summary with { SkippedPlaylists = [.. skippedPlaylists] };
    }

    /// <summary>
    /// Checks the songs in Navidrome playlists, using what the server reports about each one: no file is opened, so
    /// nothing is unreadable or damaged. A song in several playlists is checked once and lists them all. The server
    /// leaves out songs whose file it can't find, so a playlist's missing songs are counted (its song count less the
    /// songs returned) but can't be listed. A playlist that fails to load is skipped and named; a failure to list the
    /// playlists at all (a wrong address or password) fails the scan.
    /// With <paramref name="findBetterCopies"/>, each flagged song is also looked up in the library
    /// (<see cref="UpgradeMatcher"/>), and the best copy that passes the same checks goes into
    /// <see cref="ScanResult.BetterCopy"/>. A search that fails leaves that song without one and is counted in
    /// <see cref="ScanSummary.BetterCopySearchFailures"/>; it never stops the scan.
    /// </summary>
    public async Task<ScanSummary> ScanNavidromeAsync(
        INavidromeClient client,
        IReadOnlyList<string> playlistIds,
        QualityCriteria criteria,
        bool findBetterCopies = false,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var navidromeCriteria = criteria with { IncludeUnreadable = false, IncludeMissing = false };
        var matcher = findBetterCopies ? new UpgradeMatcher(client, navidromeCriteria) : null;
        var skippedPlaylists = new List<string>();
        var shortfalls = new List<PlaylistShortfall>();
        var summary = await RunAsync(async tally =>
        {
            // Names for playlists that then fail to load; this call also checks the address and sign-in.
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var playlist in await client.GetPlaylistsAsync(cancellationToken))
                names.TryAdd(playlist.Id, playlist.Name);

            var bySong = new Dictionary<string, Item>(StringComparer.Ordinal);
            var order = new List<Item>();
            foreach (var id in playlistIds.Distinct(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = names.TryGetValue(id, out var known) && !string.IsNullOrWhiteSpace(known) ? known : $"Playlist {id}";
                NavidromePlaylistDetail detail;
                try { detail = await client.GetPlaylistAsync(id, cancellationToken); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    skippedPlaylists.Add(names.ContainsKey(id) ? name : $"{name} (no longer on the server)");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(detail.Playlist.Name)) name = detail.Playlist.Name;
                var missing = Math.Max(0, detail.Playlist.SongCount - detail.Entries.Count);
                if (missing > 0)
                {
                    shortfalls.Add(new(name, missing));
                    Interlocked.Add(ref tally.Missing, missing);
                }

                var playlistRef = new NavidromePlaylistRef(id, name);
                foreach (var song in detail.Entries)
                {
                    var info = song.ToAudioInfo();
                    var key = string.IsNullOrEmpty(song.Id) ? info.Path : song.Id;
                    if (bySong.TryGetValue(key, out var item))
                    {
                        if (!item.PlaylistRefs!.Any(p => p.Id == id))
                        {
                            item.PlaylistRefs!.Add(playlistRef);
                            item.Playlists!.Add(name);
                        }
                        continue;
                    }
                    item = new Item(info.Path, [name], Exists: true) { Known = info, SongId = song.Id, Song = song, PlaylistRefs = [playlistRef] };
                    bySong.Add(key, item);
                    order.Add(item);
                    Interlocked.Increment(ref tally.Found);
                }
                tally.Report(false);
            }
            return order;
        }, navidromeCriteria, progress, cancellationToken, matcher is null ? null : (item, ct) => matcher.FindAsync(item.Song!, ct));

        return summary with { SkippedPlaylists = [.. skippedPlaylists], MissingByPlaylist = [.. shortfalls] };
    }

    /// <summary>One line of one playlist, and where it points on this PC.</summary>
    private sealed class PlaylistEntry(string playlist, string line, string playlistFolder, string path, bool exists)
    {
        public string Playlist { get; } = playlist;
        public string Line { get; } = line;
        public string PlaylistFolder { get; } = playlistFolder;
        public string Path { get; set; } = path;
        public bool Exists { get; set; } = exists;
    }

    /// <summary>A path the system can't use (a character Windows forbids, say) is a missing song, not a failed scan.</summary>
    private static string Resolve(PlaylistPathResolver resolver, string line, string playlistFolder, out bool exists)
    {
        try { return resolver.Resolve(line, playlistFolder, out exists); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            exists = false;
            return line;
        }
    }

    /// <summary>Lists everything first, so progress can show a total, then checks the files in parallel.</summary>
    private async Task<ScanSummary> RunAsync(
        Func<Tally, Task<List<Item>>> list,
        QualityCriteria criteria,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken,
        Func<Item, CancellationToken, Task<BetterCopy?>>? findBetterCopy = null)
    {
        var tally = new Tally(progress);
        var results = new ConcurrentBag<ScanResult>();

        async ValueTask Check(AudioInfo info, Item item)
        {
            var reasons = QualityEvaluator.Evaluate(info, criteria);
            if (reasons.Count == 0) return;
            var source = item.SongId is { } songId ? new NavidromeSource(songId, [.. item.PlaylistRefs ?? []]) : null;

            BetterCopy? better = null;
            if (findBetterCopy is not null && item.Song is not null)
            {
                try
                {
                    better = await findBetterCopy(item, cancellationToken);
                    if (better is not null) Interlocked.Increment(ref tally.BetterCopies);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Cancelled mid-search: still list the song, so the partial report has it.
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref tally.SearchFailures);
                }
            }

            results.Add(new ScanResult(info, reasons, item.Playlists, source, better));
            Interlocked.Increment(ref tally.Flagged);
        }

        var cancelled = false;
        try
        {
            var items = await Task.Run(() => list(tally), cancellationToken);
            foreach (var item in items.Where(i => !i.Exists))
                await Check(AudioInfo.NotFound(item.Path), item);
            Volatile.Write(ref tally.ListingDone, true);
            tally.Report(true);

            await Parallel.ForEachAsync(items.Where(i => i.Exists), new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, maxParallelism),
                CancellationToken = cancellationToken,
            }, async (item, _) =>
            {
                AudioInfo info;
                try { info = item.Known ?? probe.Probe(item.Path); }
                catch (Exception ex) { info = AudioInfo.Unreadable(item.Path, ex.Message); }

                if (!info.IsReadable) Interlocked.Increment(ref tally.Unreadable);
                await Check(info, item);
                Interlocked.Increment(ref tally.Scanned);
                tally.Report(false);
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        tally.Report(true);

        var sorted = results.OrderBy(r => r.Info.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new ScanSummary(sorted, tally.Scanned, tally.Unreadable, cancelled, tally.Elapsed, [], tally.Missing)
        {
            BetterCopies = tally.BetterCopies,
            BetterCopySearchFailures = tally.SearchFailures,
        };
    }

    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.System,
    };

    /// <summary>
    /// Every file under the folder, each real folder visited once. .NET's own recursion follows junctions and
    /// symbolic links blindly, so a link back to a parent folder would list the same files over and over. Here a
    /// linked folder is followed only if the folder it points to hasn't been listed already.
    /// A folder that can't be opened goes into <paramref name="skipped"/> and the walk goes on. On a network share
    /// this happens when a folder's real name isn't valid on Windows (a trailing dot or space, a colon…): the
    /// server lists it under a mangled short name such as <c>LRETEW~2</c> that can't then be opened.
    /// </summary>
    private static IEnumerable<string> ListFiles(string root, List<string> skipped)
    {
        var rootPath = Path.GetFullPath(root);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(string Path, string Real)>();
        pending.Push((rootPath, RealPath(new DirectoryInfo(rootPath), parentReal: null) ?? rootPath));

        while (pending.Count > 0)
        {
            var (folder, real) = pending.Pop();
            if (!visited.Add(Path.TrimEndingDirectorySeparator(real)))
                continue;

            // Read fully inside the try: a yield can't sit in a try with a catch.
            string[] files;
            var subfolders = new List<(string, string)>();
            try
            {
                files = Directory.GetFiles(folder, "*", OneLevel);
                foreach (var sub in new DirectoryInfo(folder).EnumerateDirectories("*", OneLevel))
                {
                    if (RealPath(sub, real) is { } subReal)
                        subfolders.Add((sub.FullName, subReal));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (skipped) skipped.Add(folder);
                continue;
            }

            foreach (var file in files)
                yield return file;

            // Pushed in reverse so folders are listed in their natural order.
            for (var i = subfolders.Count - 1; i >= 0; i--)
                pending.Push(subfolders[i]);
        }
    }

    /// <summary>Where a folder really is: a link's final target, otherwise its name under the parent's real path. Null for a broken link.</summary>
    private static string? RealPath(DirectoryInfo folder, string? parentReal)
    {
        try
        {
            if (folder.LinkTarget is not null)
                return folder.ResolveLinkTarget(returnFinalTarget: true) is { } target && Directory.Exists(target.FullName) ? target.FullName : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return parentReal is null ? folder.FullName : Path.Combine(parentReal, folder.Name);
    }
}
