using System.Globalization;

namespace MusicQuality.Core;

public static class QualityEvaluator
{
    /// <summary>Every reason the file falls short. An empty list means it passes. Unknown values are never flagged.</summary>
    public static IReadOnlyList<string> Evaluate(AudioInfo info, QualityCriteria criteria)
    {
        if (info.IsMissing)
            return criteria.IncludeMissing ? ["Not found"] : [];
        if (!info.IsReadable)
            return criteria.IncludeUnreadable ? [$"Unreadable: {info.Error}"] : [];

        var reasons = new List<string>();
        if (criteria.IncludeUnreadable && info.Damage is { } damage)
            reasons.Add($"Possibly damaged: {damage}");
        if (!info.IsLossless)
        {
            if (criteria.FlagAllLossy)
                reasons.Add($"Lossy ({info.Format})");
            if (criteria.MinBitrateKbps is { } minKbps && info.BitrateKbps is > 0 and var kbps && kbps < minKbps)
                reasons.Add($"{kbps} kbps < {minKbps} kbps");
        }
        if (criteria.MinSampleRateHz is { } minHz && info.SampleRateHz is > 0 and var hz && hz < minHz)
            reasons.Add($"{Khz(hz)} kHz < {Khz(minHz)} kHz");
        if (info.IsLossless && criteria.MinBitDepth is { } minBits && info.BitDepth is > 0 and var bits && bits < minBits)
            reasons.Add($"{bits}-bit < {minBits}-bit");
        return reasons;
    }

    private static string Khz(int hz) => (hz / 1000.0).ToString("0.##", CultureInfo.InvariantCulture);
}
