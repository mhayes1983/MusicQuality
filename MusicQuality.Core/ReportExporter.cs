using System.Globalization;

namespace MusicQuality.Core;

public static class ReportExporter
{
    /// <summary>
    /// Writes the chosen outputs to the folder, named by the time so runs never overwrite each other. When a name is
    /// already taken (two runs in the same second), a "-2", "-3"… suffix is added; an existing file is never replaced.
    /// Returns the paths written: none when there are no results, since an empty report holds nothing to act on.
    /// </summary>
    public static IReadOnlyList<string> Export(IReadOnlyList<ScanResult> results, OutputOptions options, string folder, DateTime now)
    {
        if (!options.WriteCsv && !options.WriteM3u)
            throw new ArgumentException("Choose at least one output format.", nameof(options));
        if (results.Count == 0)
            return [];

        Directory.CreateDirectory(folder);
        var baseStem = Path.Combine(folder, "MusicQuality-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        for (var n = 1; ; n++)
        {
            var stem = n == 1 ? baseStem : $"{baseStem}-{n.ToString(CultureInfo.InvariantCulture)}";
            var csv = options.WriteCsv ? stem + ".csv" : null;
            var m3u = options.WriteM3u ? stem + ".m3u8" : null;
            if ((csv is not null && File.Exists(csv)) || (m3u is not null && File.Exists(m3u)))
                continue;

            // The writers create files with CreateNew, so even a file appearing after the check above is never replaced.
            var written = new List<string>();
            if (csv is not null)
            {
                CsvReportWriter.WriteFile(csv, results, options.CsvColumns);
                written.Add(csv);
            }
            if (m3u is not null)
            {
                M3uWriter.WriteFile(m3u, results, options.M3uStyle);
                written.Add(m3u);
            }
            return written;
        }
    }
}
