using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MusicQuality.Core;

namespace MusicQuality.Desktop;

/// <summary>The window's state. All scanning and writing is done by Core; this only gathers choices and shows progress.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly SettingsStore store;
    private IReadOnlyList<string> lastOutputs = [];

    public MainViewModel(SettingsStore store)
    {
        this.store = store;
        Apply(store.Load());
    }

    /// <summary>Shows a folder picker starting at the given folder; set by the window.</summary>
    public Func<string, string?> PickFolder { get; set; } = _ => null;

    public static IReadOnlyList<int> BitrateChoices { get; } = [96, 128, 160, 192, 224, 256, 320];
    public static IReadOnlyList<int> SampleRateChoices { get; } = [22050, 32000, 44100, 48000, 96000];
    public static IReadOnlyList<int> BitDepthChoices { get; } = [16, 24];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string scanFolder = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string outputFolder = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool checkBitrate;

    [ObservableProperty]
    private int bitrateKbps;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool flagAllLossy;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool checkSampleRate;

    [ObservableProperty]
    private int sampleRateHz;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool checkBitDepth;

    [ObservableProperty]
    private int bitDepth;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool includeUnreadable;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool writeCsv;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool writeM3u;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvArtist;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvSong;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvAlbum;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvFullPath;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvAudioDetails;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Problem)), NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool csvReasons;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(M3uArtistSong))]
    private bool m3uFullPath = true;

    public bool M3uArtistSong
    {
        get => !M3uFullPath;
        set => M3uFullPath = !value;
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle)), NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(OpenOutputFolderCommand))]
    private bool isScanning;

    public bool IsIdle => !IsScanning;

    [ObservableProperty]
    private bool isListing;

    [ObservableProperty]
    private int found;

    [ObservableProperty]
    private int scanned;

    [ObservableProperty]
    private string status = "Choose a folder and press Scan.";

    [ObservableProperty]
    private IReadOnlyList<ScanResult> results = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenOutputFolderCommand))]
    private bool hasOutput;

    private CsvColumns CsvColumns =>
        (CsvArtist ? CsvColumns.Artist : 0) | (CsvSong ? CsvColumns.Song : 0) | (CsvAlbum ? CsvColumns.Album : 0) |
        (CsvFullPath ? CsvColumns.FullPath : 0) | (CsvAudioDetails ? CsvColumns.AudioDetails : 0) | (CsvReasons ? CsvColumns.Reasons : 0);

    /// <summary>Why Scan is unavailable, or null when it's ready.</summary>
    public string? Problem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ScanFolder)) return "Choose a folder to scan.";
            if (!Directory.Exists(ScanFolder)) return "The folder to scan doesn't exist.";
            if (!CheckBitrate && !FlagAllLossy && !CheckSampleRate && !CheckBitDepth && !IncludeUnreadable) return "Choose at least one quality check.";
            if (!WriteCsv && !WriteM3u) return "Choose CSV, M3U or both.";
            if (WriteCsv && CsvColumns == CsvColumns.None) return "Choose at least one CSV column.";
            if (string.IsNullOrWhiteSpace(OutputFolder)) return "Choose an output folder.";
            return null;
        }
    }

    public AppSettings ToSettings() => new()
    {
        ScanFolder = ScanFolder,
        OutputFolder = OutputFolder,
        CheckBitrate = CheckBitrate,
        BitrateKbps = BitrateKbps,
        FlagAllLossy = FlagAllLossy,
        CheckSampleRate = CheckSampleRate,
        SampleRateHz = SampleRateHz,
        CheckBitDepth = CheckBitDepth,
        BitDepth = BitDepth,
        IncludeUnreadable = IncludeUnreadable,
        Output = new()
        {
            WriteCsv = WriteCsv,
            WriteM3u = WriteM3u,
            CsvColumns = CsvColumns,
            M3uStyle = M3uFullPath ? M3uEntryStyle.FullPath : M3uEntryStyle.ArtistSong,
        },
    };

    public void SaveSettings()
    {
        try { store.Save(ToSettings()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Settings are a convenience; never block closing. */ }
    }

    private void Apply(AppSettings s)
    {
        ScanFolder = s.ScanFolder;
        OutputFolder = string.IsNullOrWhiteSpace(s.OutputFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : s.OutputFolder;
        CheckBitrate = s.CheckBitrate;
        BitrateKbps = Pick(BitrateChoices, s.BitrateKbps, 256);
        FlagAllLossy = s.FlagAllLossy;
        CheckSampleRate = s.CheckSampleRate;
        SampleRateHz = Pick(SampleRateChoices, s.SampleRateHz, 44100);
        CheckBitDepth = s.CheckBitDepth;
        BitDepth = Pick(BitDepthChoices, s.BitDepth, 16);
        IncludeUnreadable = s.IncludeUnreadable;
        WriteCsv = s.Output.WriteCsv;
        WriteM3u = s.Output.WriteM3u;
        var columns = s.Output.CsvColumns == CsvColumns.None ? CsvColumns.All : s.Output.CsvColumns;
        CsvArtist = columns.HasFlag(CsvColumns.Artist);
        CsvSong = columns.HasFlag(CsvColumns.Song);
        CsvAlbum = columns.HasFlag(CsvColumns.Album);
        CsvFullPath = columns.HasFlag(CsvColumns.FullPath);
        CsvAudioDetails = columns.HasFlag(CsvColumns.AudioDetails);
        CsvReasons = columns.HasFlag(CsvColumns.Reasons);
        M3uFullPath = s.Output.M3uStyle == M3uEntryStyle.FullPath;
    }

    private static int Pick(IReadOnlyList<int> choices, int value, int fallback) => choices.Contains(value) ? value : fallback;

    [RelayCommand]
    private void BrowseScanFolder()
    {
        if (PickFolder(ScanFolder) is { } folder) ScanFolder = folder;
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        if (PickFolder(OutputFolder) is { } folder) OutputFolder = folder;
    }

    private bool CanScan() => !IsScanning && Problem is null;

    [RelayCommand(CanExecute = nameof(CanScan), IncludeCancelCommand = true)]
    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        IsScanning = true;
        HasOutput = false;
        Results = [];
        Found = Scanned = 0;
        IsListing = true;
        Status = "Finding audio files…";
        SaveSettings();
        var settings = ToSettings();

        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                Found = p.Found;
                Scanned = p.Scanned;
                IsListing = !p.ListingDone;
                Status = p.ListingDone
                    ? $"Scanned {p.Scanned:N0} of {p.Found:N0} · {p.Flagged:N0} flagged · {p.Unreadable:N0} unreadable"
                    : $"Finding audio files… {p.Found:N0} so far";
            });

            var scanner = new LibraryScanner(new TagLibAudioProbe());
            var summary = await scanner.ScanAsync(settings.ScanFolder, settings.ToCriteria(), progress, cancellationToken);
            Results = summary.Flagged;

            lastOutputs = await Task.Run(() => ReportExporter.Export(summary.Flagged, settings.Output, settings.OutputFolder, DateTime.Now));
            HasOutput = lastOutputs.Count > 0;

            var what = summary.Cancelled ? "Cancelled after" : "Done:";
            var saved = lastOutputs.Count == 0
                ? "Nothing flagged, so no files were saved."
                : $"Saved {string.Join(" and ", lastOutputs.Select(Path.GetFileName))}" + (summary.Cancelled ? " (partial list)." : ".");
            Status = $"{what} {summary.Scanned:N0} files scanned in {CsvReportWriter.FormatDuration(summary.Elapsed)} · {summary.Flagged.Count:N0} flagged · " +
                     $"{summary.Unreadable:N0} unreadable. {saved}" + SkippedText(summary.SkippedFolders);
        }
        catch (Exception ex)
        {
            Status = "Scan failed: " + ex.Message;
        }
        finally
        {
            IsListing = false;
            IsScanning = false;
        }
    }

    /// <summary>Names the folders the scan couldn't open, so their files aren't silently missing.</summary>
    private static string SkippedText(IReadOnlyList<string> skipped) => skipped.Count switch
    {
        0 => "",
        1 => $" Couldn't open 1 folder, so it was skipped: {skipped[0]}",
        _ => $" Couldn't open {skipped.Count:N0} folders, so they were skipped, including {skipped[0]}",
    };

    /// <summary>
    /// Cancels a running scan and completes once it has finished, including writing what it found.
    /// Never throws: the scan reports its own failures in <see cref="Status"/>.
    /// </summary>
    public Task StopScanAsync()
    {
        if (!IsScanning) return Task.CompletedTask;
        ScanCancelCommand.Execute(null);
        Status = "Cancelling and saving what was found…";
        return ScanCommand.ExecutionTask ?? Task.CompletedTask;
    }

    private bool CanOpenOutputFolder() => HasOutput && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanOpenOutputFolder))]
    private void OpenOutputFolder()
    {
        if (lastOutputs.Count == 0) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{lastOutputs[0]}\"") { UseShellExecute = true });
    }
}
