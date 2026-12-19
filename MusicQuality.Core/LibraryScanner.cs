using System.Collections.Concurrent;
using System.Diagnostics;

namespace MusicQuality.Core;

/// <summary>Finds the audio files under a folder, or in playlists, and checks each one. One bad file never stops a scan.</summary>
public sealed class LibraryScanner(IAudioProbe probe, int maxParallelism = 4)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>A file to check, the playlists it came from (none for a folder scan), and whether it's on disk.</summary>
    private sealed record Item(string Path, List<string>? Playlists, bool Exists);

    /// <summary>Counts shared by the listing and checking phases, and the progress reports made from them.</summary>
    private sealed class Tally(IProgress<ScanProgress>? progress)
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly object reportLock = new();
        private TimeSpan lastReport;
        public int Found, Scanned, Flagged, Unreadable, Missing;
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
            return list;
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
            var byPath = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            var order = new List<Item>();
            foreach (var playlist in playlists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<string> entries;
                try { entries = PlaylistReader.ReadEntries(playlist); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    skippedPlaylists.Add(playlist);
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(playlist);
                var playlistFolder = Path.GetDirectoryName(Path.GetFullPath(playlist)) ?? "";
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string path;
                    bool exists;
                    try { path = resolver.Resolve(entry, playlistFolder, out exists); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        (path, exists) = (entry, false);
                    }
                    if (!AudioFormats.IsAudioFile(path)) continue;

                    if (byPath.TryGetValue(path, out var known))
                    {
                        if (!known.Playlists!.Contains(name)) known.Playlists.Add(name);
                        continue;
                    }
                    var item = new Item(path, [name], exists);
                    byPath.Add(path, item);
                    order.Add(item);
                    Interlocked.Increment(ref exists ? ref tally.Found : ref tally.Missing);
                    tally.Report(false);
                }
            }
            return order;
        }, criteria, progress, cancellationToken);

        return summary with { SkippedPlaylists = [.. skippedPlaylists] };
    }

    /// <summary>Lists everything first, so progress can show a total, then checks the files in parallel.</summary>
    private async Task<ScanSummary> RunAsync(
        Func<Tally, List<Item>> list,
        QualityCriteria criteria,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var tally = new Tally(progress);
        var results = new ConcurrentBag<ScanResult>();

        void Check(AudioInfo info, Item item)
        {
            var reasons = QualityEvaluator.Evaluate(info, criteria);
            if (reasons.Count == 0) return;
            results.Add(new ScanResult(info, reasons, item.Playlists));
            Interlocked.Increment(ref tally.Flagged);
        }

        var cancelled = false;
        try
        {
            var items = await Task.Run(() => list(tally), cancellationToken);
            foreach (var item in items.Where(i => !i.Exists))
                Check(AudioInfo.NotFound(item.Path), item);
            Volatile.Write(ref tally.ListingDone, true);
            tally.Report(true);

            await Parallel.ForEachAsync(items.Where(i => i.Exists), new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, maxParallelism),
                CancellationToken = cancellationToken,
            }, (item, _) =>
            {
                AudioInfo info;
                try { info = probe.Probe(item.Path); }
                catch (Exception ex) { info = AudioInfo.Unreadable(item.Path, ex.Message); }

                if (!info.IsReadable) Interlocked.Increment(ref tally.Unreadable);
                Check(info, item);
                Interlocked.Increment(ref tally.Scanned);
                tally.Report(false);
                return ValueTask.CompletedTask;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        tally.Report(true);

        var sorted = results.OrderBy(r => r.Info.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new ScanSummary(sorted, tally.Scanned, tally.Unreadable, cancelled, tally.Elapsed, [], tally.Missing);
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
