using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicQuality.Core;

/// <summary>The window's last-used choices. Thresholds are kept while their check is off, so turning it back on restores them.</summary>
public sealed record AppSettings
{
    public string ScanFolder { get; init; } = "";
    public string OutputFolder { get; init; } = "";
    public bool CheckBitrate { get; init; } = true;
    public int BitrateKbps { get; init; } = 256;
    public bool FlagAllLossy { get; init; }
    public bool CheckSampleRate { get; init; }
    public int SampleRateHz { get; init; } = 44100;
    public bool CheckBitDepth { get; init; }
    public int BitDepth { get; init; } = 16;
    public bool IncludeUnreadable { get; init; } = true;
    public OutputOptions Output { get; init; } = new();

    public QualityCriteria ToCriteria() => new()
    {
        MinBitrateKbps = CheckBitrate ? BitrateKbps : null,
        FlagAllLossy = FlagAllLossy,
        MinSampleRateHz = CheckSampleRate ? SampleRateHz : null,
        MinBitDepth = CheckBitDepth ? BitDepth : null,
        IncludeUnreadable = IncludeUnreadable,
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
            Output = loaded.Output ?? new(),
        };

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
        File.Move(temp, path, overwrite: true);
    }
}
