namespace MusicQuality.Core;

/// <summary>A file that fell short, and why.</summary>
public sealed record ScanResult(AudioInfo Info, IReadOnlyList<string> Reasons)
{
    public string ReasonText => string.Join("; ", Reasons);
}

public readonly record struct ScanProgress(int Found, int Scanned, int Flagged, int Unreadable, bool ListingDone);

public sealed record ScanSummary(IReadOnlyList<ScanResult> Flagged, int Scanned, int Unreadable, bool Cancelled, TimeSpan Elapsed);
