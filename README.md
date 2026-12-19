# MusicQuality

A Windows desktop app that scans a music collection and lists the files below the quality you want, as a CSV or an M3U playlist, so you can find better copies later. It only reads your music files: nothing is changed, moved or re-tagged. The one thing it can change is a Navidrome playlist, when you ask it to swap in a better copy (see below).

## Features

- Scans a folder and every folder inside it, or only the songs in the M3U playlists (`.m3u`, `.m3u8`) you pick one by one or a folder at a time (that folder's playlists only, not its subfolders). Formats: MP3, AAC/M4A, ALAC, Ogg Vorbis, Opus, WMA (and WMA Lossless), Musepack, FLAC, WAV, AIFF, APE, WavPack and DSD (DSF)
- Or scans the playlists on a **Navidrome** server, using what the server reports about each song (no file is opened, so it needs no access to the music folder). Enter the server address, username and password, press **Load playlists** and tick the ones to scan; each shows its song count and whether it's smart, read-only or someone else's. **Test connection** checks the address and sign-in. The password is sent as a salted token in the request body, never in a URL, and if you tick **Remember password** it's stored encrypted for your Windows account (DPAPI), not as plain text. Plain `http://` is fine on your local network; for any other address you'll see a warning to use `https://`. Navidrome leaves songs whose file it can't find out of a playlist, so those are counted per playlist in the status rather than listed. Full paths are the server's own paths (`/music/…`). Scanning changes nothing on the server.
- **Better copies**: with "Look for better copies in the library" on (the default), each flagged Navidrome song is looked up in your library for a copy you already have that passes the same checks. It must have the same title and main artist (ignoring "feat." credits, case and punctuation) and be within 3 seconds of the same length. Lossless copies win, then the highest bitrate, then the closest length. The best one is shown in a **Better copy** column with its quality and album, such as "FLAC 16-bit 44.1 kHz · Deluxe Edition · 2 more", and the status says how many flagged songs have one. Nothing is swapped until you use **Update playlists**.
- **Update playlists…** (Navidrome only) swaps the better copies the last scan found into your playlists, each in the same place as the song it replaces. It lists every swap with a tick box and a note, and only your own plain playlists can change: someone else's, smart and read-only ones (such as playlists auto-imported from `.m3u` files) are left alone, and so is any playlist holding songs the server can't find, because rewriting it would drop those songs for good. It asks before changing anything, saves every playlist it will change to `%LOCALAPPDATA%\MusicQuality\Backups\playlists-yyyyMMdd-HHmmss-<playlist name>.json` first (with "+ N more" when it changes several), and reads each one back afterwards to check it. **Restore from backup…** puts playlists back from one of those files, undoing anything changed in them since.
- Quality checks you can combine:
  - **Lossy, below a bitrate** (96 to 320 kbps); VBR files use their average bitrate
  - **Lossy at any bitrate**, for an all-lossless collection
  - **Sample rate below** 22.05, 32, 44.1, 48 or 96 kHz, for any format
  - **Lossless, bit depth below** 16 or 24 bits (DSD is 1-bit by design, so it's never flagged for bit depth)
  - **Unreadable or damaged files** (not for Navidrome scans, which open no files)
  - **Songs in a playlist but missing from disk** (`.m3u` playlist scans only), listed as "Not found"
- For Navidrome scans, an `.m4a` or `.wma` counts as ALAC or WMA Lossless only when its bitrate is above 400 kbps, since the server doesn't name the codec
- Playlists written by a music server name songs by the server's paths, such as `/music/Artist/Album/01 - Song.mp3`. MusicQuality finds where those live by looking under the folders above the playlist. For a playlist in `Z:\Media\Music\PlayLists`, `/music` is matched to `Z:\Media\Music`. Paths relative to the playlist and ordinary Windows paths work too. Playlists can be UTF-8 or older Windows (ANSI) text. A song in several playlists is checked once.
- A WAV holding MP3, ADPCM or another lossy codec counts as lossy
- Links and junctions inside the folder are followed, but each folder is scanned only once
- Each flagged file lists every reason it fell short
- **CSV** output with the columns you choose: Artist, Song name, Album, Full path, Audio details (format, codec, lossless, bitrate, sample rate, bit depth, channels, duration, size), Reasons, for playlist and Navidrome scans Playlists (which playlists each song is in), and for Navidrome scans Better copy (its quality and album, and its path). It opens in Excel with accented names intact. A tag starting with `=`, `+`, `-` or `@` gets a leading `'`, so a spreadsheet shows it as text instead of running it as a formula.
- **M3U** output (`.m3u8`) as either a playlist of full paths that players can open, or a plain "Artist - Song name" list to work from. Unreadable and "Not found" files are left out, since there's nothing to play.
- Progress while it scans and a preview of the flagged files, which scrolls sideways on a narrow window; drag a column's edge to resize it. You can Cancel or close the window at any time, and what was found so far is still saved.
- Output files are named by date and time, so runs never overwrite each other (two in the same second get a `-2` suffix). When nothing is flagged, no files are written.
- Remembers your last folder, playlists or Navidrome server and playlists, checks and output choices
- Follows Windows light and dark mode

## Requirements

Windows 10 or 11. The release is a single self-contained `.exe`, so .NET doesn't need to be installed. Building from source needs the .NET 11 SDK.

## Build and run

```bash
dotnet build MusicQuality.slnx
dotnet test MusicQuality.Core.Tests/MusicQuality.Core.Tests.csproj
dotnet test MusicQuality.Desktop.Tests/MusicQuality.Desktop.Tests.csproj
dotnet run --project MusicQuality.Desktop
```

## Releases

Raise `<Version>` in `Directory.Build.props` and merge to `master`. The release workflow tests, builds the single-file exe and publishes it as a GitHub release tagged `v{version}`.

## Not included

- Upgrading, replacing or deleting music files (Update playlists only changes which copy a Navidrome playlist points at)
- Detecting "fake" lossless files (FLAC or WAV made from an MP3), which needs spectral analysis

## Licence

MIT. See [LICENSE](LICENSE). Audio is read with [TagLib#](https://github.com/mono/taglib-sharp) (LGPL 2.1).
