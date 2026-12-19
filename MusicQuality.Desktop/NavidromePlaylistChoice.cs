using CommunityToolkit.Mvvm.ComponentModel;
using MusicQuality.Core;

namespace MusicQuality.Desktop;

/// <summary>One Navidrome playlist in the window's checklist.</summary>
public sealed partial class NavidromePlaylistChoice(NavidromePlaylist playlist, string username) : ObservableObject
{
    public NavidromePlaylist Playlist { get; } = playlist;

    public string Name => string.IsNullOrWhiteSpace(Playlist.Name) ? $"Playlist {Playlist.Id}" : Playlist.Name;

    /// <summary>The song count, and what limits changing the playlist later: smart, read-only, or someone else's.</summary>
    public string Details
    {
        get
        {
            var parts = new List<string> { $"{Playlist.SongCount:N0} song{(Playlist.SongCount == 1 ? "" : "s")}" };
            if (Playlist.IsSmart) parts.Add("smart");
            if (Playlist.IsReadOnly) parts.Add("read-only");
            if (!Playlist.IsOwnedBy(username)) parts.Add($"owned by {Playlist.Owner}");
            return string.Join(" · ", parts);
        }
    }

    [ObservableProperty]
    private bool isSelected;
}
