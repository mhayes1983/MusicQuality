namespace MusicQuality.Core;

public interface IAudioProbe
{
    /// <summary>Reads a file's audio properties and tags. Never throws for a bad file: it returns one with <see cref="AudioInfo.Error"/> set.</summary>
    AudioInfo Probe(string path);
}
