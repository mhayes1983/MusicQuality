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
                foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System,
                }))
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
        return new ScanSummary(sorted, scanned, unreadable, cancelled, clock.Elapsed);
    }
}
