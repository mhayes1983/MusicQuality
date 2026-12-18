using System.Globalization;

namespace MusicQuality.Core;

public static class ReportExporter
{
    /// <summary>
    /// Writes the chosen outputs to the folder, named by the time so runs never overwrite each other.
    /// Returns the paths written.
    /// </summary>
    public static IReadOnlyList<string> Export(IReadOnlyList<ScanResult> results, OutputOptions options, string folder, DateTime now)
    {
        if (!options.WriteCsv && !options.WriteM3u)
            throw new ArgumentException("Choose at least one output format.", nameof(options));

        Directory.CreateDirectory(folder);
        var stem = Path.Combine(folder, "MusicQuality-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        var written = new List<string>();
        if (options.WriteCsv)
        {
            var path = stem + ".csv";
            CsvReportWriter.WriteFile(path, results, options.CsvColumns);
            written.Add(path);
        }
        if (options.WriteM3u)
        {
            var path = stem + ".m3u8";
            M3uWriter.WriteFile(path, results, options.M3uStyle);
            written.Add(path);
        }
        return written;
    }
}
