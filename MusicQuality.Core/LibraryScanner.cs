using System.Collections.Concurrent;
using System.Diagnostics;

namespace MusicQuality.Core;

/// <summary>Finds the audio files under a folder and checks each one. One bad file never stops a scan.</summary>
public sealed class LibraryScanner(IAudioProbe probe, int maxParallelism = 4)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    public async Task<ScanSummary> ScanAsync(
        string root,
        QualityCriteria criteria,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Folder not found: {root}");

        var clock = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        var reportLock = new object();
        int found = 0, scanned = 0, flagged = 0, unreadable = 0;
        var listingDone = false;
        var results = new ConcurrentBag<ScanResult>();
        var skippedFolders = new List<string>();

        void Report(bool force)
        {
            if (progress is null) return;
            lock (reportLock)
            {
                if (!force && clock.Elapsed - lastReport < ReportEvery) return;
                lastReport = clock.Elapsed;
                progress.Report(new(Volatile.Read(ref found), Volatile.Read(ref scanned), Volatile.Read(ref flagged), Volatile.Read(ref unreadable), Volatile.Read(ref listingDone)));
            }
        }

        var cancelled = false;
        try
        {
            // List everything first, so progress can show a total.
            var files = await Task.Run(() =>
            {
                var list = new List<string>();
                foreach (var file in ListFiles(root, skippedFolders))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!AudioFormats.IsAudioFile(file)) continue;
                    list.Add(file);
                    Interlocked.Increment(ref found);
                    Report(false);
                }
                return list;
            }, cancellationToken);
            Volatile.Write(ref listingDone, true);
            Report(true);

            await Parallel.ForEachAsync(files, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, maxParallelism),
                CancellationToken = cancellationToken,
            }, (file, _) =>
            {
                AudioInfo info;
                try { info = probe.Probe(file); }
                catch (Exception ex) { info = AudioInfo.Unreadable(file, ex.Message); }

                if (!info.IsReadable) Interlocked.Increment(ref unreadable);
                var reasons = QualityEvaluator.Evaluate(info, criteria);
                if (reasons.Count > 0)
                {
                    results.Add(new ScanResult(info, reasons));
                    Interlocked.Increment(ref flagged);
                }
                Interlocked.Increment(ref scanned);
                Report(false);
                return ValueTask.CompletedTask;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        Report(true);

        var sorted = results.OrderBy(r => r.Info.Path, StringComparer.OrdinalIgnoreCase).ToList();
        lock (skippedFolders)
            return new ScanSummary(sorted, scanned, unreadable, cancelled, clock.Elapsed, [.. skippedFolders]);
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
