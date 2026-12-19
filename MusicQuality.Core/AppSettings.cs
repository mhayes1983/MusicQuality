using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicQuality.Core;

public enum ScanMode
{
    /// <summary>Every audio file under <see cref="AppSettings.ScanFolder"/>.</summary>
    Folder,
    /// <summary>The songs in <see cref="AppSettings.Playlists"/>.</summary>
    Playlists,
    /// <summary>The songs in <see cref="NavidromeSettings.PlaylistIds"/> on a Navidrome server.</summary>
    Navidrome,
}

/// <summary>The Navidrome server and playlists to scan.</summary>
public sealed record NavidromeSettings
{
    public string ServerUrl { get; init; } = "";
    public string Username { get; init; } = "";
    /// <summary>The server's IDs for the playlists to scan. A list, so records compare it by reference.</summary>
    public IReadOnlyList<string> PlaylistIds { get; init; } = [];
    public bool RememberPassword { get; init; } = true;
    /// <summary>Looks in the library for a better copy of each flagged song.</summary>
    public bool FindBetterCopies { get; init; } = true;
    /// <summary>The password encrypted with DPAPI for the current Windows user (<see cref="PasswordProtector"/>); null when not remembered.</summary>
    public string? ProtectedPassword { get; init; }
}

/// <summary>The window's last-used choices. Thresholds are kept while their check is off, so turning it back on restores them.</summary>
public sealed record AppSettings
{
    public ScanMode ScanMode { get; init; }
    public string ScanFolder { get; init; } = "";
    /// <summary>The .m3u/.m3u8 files to scan in <see cref="ScanMode.Playlists"/> mode.</summary>
    public IReadOnlyList<string> Playlists { get; init; } = [];
    public string OutputFolder { get; init; } = "";
    public bool CheckBitrate { get; init; } = true;
    public int BitrateKbps { get; init; } = 256;
    public bool FlagAllLossy { get; init; }
    public bool CheckSampleRate { get; init; }
    public int SampleRateHz { get; init; } = 44100;
    public bool CheckBitDepth { get; init; }
    public int BitDepth { get; init; } = 16;
    public bool IncludeUnreadable { get; init; } = true;
    /// <summary>Lists playlist entries whose file isn't on disk. Applies only to playlist scans.</summary>
    public bool IncludeMissing { get; init; } = true;
    public OutputOptions Output { get; init; } = new();
    public NavidromeSettings Navidrome { get; init; } = new();

    public QualityCriteria ToCriteria() => new()
    {
        MinBitrateKbps = CheckBitrate ? BitrateKbps : null,
        FlagAllLossy = FlagAllLossy,
        MinSampleRateHz = CheckSampleRate ? SampleRateHz : null,
        MinBitDepth = CheckBitDepth ? BitDepth : null,
        // Navidrome scans read no files, so nothing can be unreadable or damaged.
        IncludeUnreadable = IncludeUnreadable && ScanMode != ScanMode.Navidrome,
        IncludeMissing = ScanMode == ScanMode.Playlists && IncludeMissing,
    };
}

/// <summary>Keeps <see cref="AppSettings"/> as JSON. A missing or damaged file gives the defaults.</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicQuality", "settings.json");

    public string Path => path;

    public AppSettings Load()
    {
        try
        {
            return File.Exists(path)
                ? Repair(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json))
                : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new();
        }
    }

    /// <summary>JSON can set any reference property to null whatever its declared type; put the defaults back.</summary>
    private static AppSettings Repair(AppSettings? loaded) => loaded is null
        ? new()
        : loaded with
        {
            ScanFolder = loaded.ScanFolder ?? "",
            OutputFolder = loaded.OutputFolder ?? "",
            Playlists = loaded.Playlists is null ? [] : [.. loaded.Playlists.Where(p => !string.IsNullOrWhiteSpace(p))],
            Output = loaded.Output ?? new(),
            Navidrome = loaded.Navidrome is not { } navidrome
                ? new()
                : navidrome with
                {
                    ServerUrl = navidrome.ServerUrl ?? "",
                    Username = navidrome.Username ?? "",
                    PlaylistIds = navidrome.PlaylistIds is null ? [] : [.. navidrome.PlaylistIds.Where(id => !string.IsNullOrWhiteSpace(id))],
                },
        };

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
        File.Move(temp, path, overwrite: true);
    }
}
