# MusicQuality

A Windows desktop app that scans a music folder and lists the files below chosen quality thresholds, so they can be upgraded later by hand. It only reports: upgrading, re-tagging or moving files is out of scope. One window holds what to scan (a folder, or a list of `.m3u`/`.m3u8` playlists), the quality checks (lossy below a bitrate, lossy at any bitrate, sample rate below, lossless bit depth below, unreadable files, and for playlists songs missing from disk), the output formats (CSV with chosen columns, M3U as a playable full-path playlist or an "Artist - Song name" list), the output folder, Scan and Cancel, progress, and a preview of the flagged files. The last choices are saved in `%LOCALAPPDATA%\MusicQuality\settings.json`.

## Layout

- `MusicQuality.Core`: all logic. Must stay free of WPF so it can be tested and reused (a command-line front end would need nothing else).
  - `TagLibAudioProbe` reads each file with TagLib# through a read-only stream and returns `AudioInfo`; a bad file comes back with `Error` set, never an exception.
  - `AudioFormats` decides which files are audio and whether each is lossless. The extension gives the default and the codec overrides it: `.m4a` is AAC or ALAC, `.wma` can be WMA Lossless, and a `.wav` is lossy unless it holds PCM (or a format TagLib doesn't name). DSD reports no bit depth, since it's always 1-bit.
  - `QualityEvaluator` turns `AudioInfo` and `QualityCriteria` into the reasons a file falls short.
  - `LibraryScanner` lists the folder, then probes in parallel (4 at a time by default) and reports `ScanProgress`. It walks folders itself rather than using .NET's recursion, which follows junctions blindly: a linked folder is followed only if its real target hasn't been listed yet, so a link loop can't list files over and over. `ScanPlaylistsAsync` lists the songs of playlists instead and shares the same probe loop: a song in several playlists is probed once and `ScanResult.Playlists` names them all.
  - `PlaylistReader` reads a playlist's entries (UTF-8, falling back to Windows-1252 for older ANSI files; `#` lines and web addresses skipped). `PlaylistPathResolver` turns them into paths here. Music servers write their own paths (`/music/Artist/…`), so for a rooted non-Windows path it tries dropping leading segments under each folder above the playlist until a file exists, then reuses that mapping (`/music` → `Z:\Media\Music`) for the rest of the scan. The scanner resolves every entry first, then resolves again the missing ones that came before the mapping was learned, and only then merges duplicates.
  - `CsvReportWriter`, `M3uWriter` and `ReportExporter` write the outputs; `AppSettings` and `SettingsStore` keep the window's choices.
- `MusicQuality.Core.Tests`: xUnit tests. They never use real music: audio is generated (`TestSupport.WriteWav`, `WriteMp3InWav`, `WriteDsf`) or faked through `IAudioProbe`. The junction-loop test makes real junctions with `mklink /J`, which needs no admin rights.
- `MusicQuality.Desktop.Tests`: xUnit tests of `MainViewModel` with no window. Its pickers (`PickFolder`, `PickPlaylists`) are delegates, so tests answer them directly; scans run against temp folders and missing playlist songs.
- `MusicQuality.Desktop`: WPF (.NET 11, Fluent theme following the system) with CommunityToolkit.Mvvm. `MainViewModel` holds the state and calls Core; the window's code-behind only shows folder and playlist pickers and, when closed mid-scan, stays open until `MainViewModel.StopScanAsync` has written the partial list. The settings groups sit in a `ScrollViewer` whose `MaxHeight` (`SpaceLeftConverter`) leaves room for Scan, the progress bar, the status and some results: anything added to the settings scrolls on a short window instead of pushing those off the bottom.
- `Directory.Build.props`: the version and shared build settings for every project. Warnings are errors.

## Commands

```bash
dotnet build MusicQuality.slnx
dotnet test MusicQuality.Core.Tests/MusicQuality.Core.Tests.csproj
dotnet test MusicQuality.Desktop.Tests/MusicQuality.Desktop.Tests.csproj
dotnet run --project MusicQuality.Desktop
```

The release build, as the workflow makes it:

```bash
dotnet publish MusicQuality.Desktop/MusicQuality.Desktop.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -o publish
```

`IncludeAllContentForSelfExtract` is required: WPF's `DirectWriteForwarder.dll` is a mixed C++/CLI assembly that can't load from inside the bundle, and without it the exe crashes at startup with `BadImageFormatException`. Always launch a published exe before releasing a change to these flags.

If the build reports locked files, MusicQuality is still running; that isn't a code error.

## Releases

`.github/workflows/release.yml` releases when a change to `Directory.Build.props` reaches `master`: it reads `<Version>`, skips a version that's already released, runs the tests, publishes the single-file exe, zips it and creates the `v{version}` tag and GitHub release. To release, raise `<Version>`. Pushing a `v*` tag still works.

## Rules

- **Music files are only ever read.** `TagLibAudioProbe` opens files through `ReadOnlyFile`, whose `WriteStream` throws, and nothing calls `Save`. Never add code that writes, renames, moves, deletes or re-tags a music file. Playlists are only read too.
- **One bad file never stops a scan.** Probe failures become unreadable results; they're counted, and listed only when "Unreadable or damaged files" is on. Files TagLib reads but marks possibly corrupt get `AudioInfo.Damage`: they're still checked as usual, and that option adds a "Possibly damaged" reason. Likewise a folder that can't be opened (on a NAS, a name Windows can't use shows up as a mangled `ABCDEF~2` that won't open) is skipped, returned in `ScanSummary.SkippedFolders` and named in the status. A playlist that can't be read goes into `ScanSummary.SkippedPlaylists` the same way.
- **Missing playlist songs aren't unreadable files.** An entry whose file isn't on disk is never probed: it becomes `AudioInfo.NotFound` (`IsMissing`), is counted in `ScanSummary.Missing` rather than `Unreadable`, and is listed as "Not found" only when "Songs in a playlist but missing from disk" is on. That check applies only to playlist scans.
- **Unknown values are never flagged.** A missing bitrate, sample rate or bit depth skips that check rather than failing it.
- **What each check covers:** bitrate and "lossy at any bitrate" apply only to lossy files, bit depth only to lossless (lossy files have none), sample rate to every file. VBR files are judged by the average bitrate TagLib reports.
- **Outputs never overwrite each other.** Files are named `MusicQuality-yyyyMMdd-HHmmss.csv` / `.m3u8`, with `-2`, `-3`… when the name is taken, and the writers open with `FileMode.CreateNew`. A scan that flags nothing writes no files, and the status says so. A cancelled scan still writes what it found, and the status says it's partial; closing the window mid-scan waits for that write before closing.
- **CSV columns keep a fixed order** (Artist, Song, Album, Full Path, the audio details, Reasons, Playlists), whichever are chosen. Playlists is dropped from folder scans, which have none to name. The file is UTF-8 with a BOM so Excel reads accented names; M3U is `.m3u8` without one. Untagged files show "Unknown Artist" and the file name as the song. A value starting with `=`, `+`, `-`, `@`, tab or CR gets a leading `'` so spreadsheets don't run tags as formulas. Unreadable and missing ("Not found") files are left out of M3U.
- **Saved settings must keep loading.** A missing or damaged `settings.json` gives the defaults, and `SettingsStore.Load` puts defaults back for any property the JSON sets to null. Renaming a property in `AppSettings` or `OutputOptions` drops that saved choice, so treat it as breaking. Enum names are saved too: `CsvColumns.All` must keep meaning the six original columns, and new installs start from `CsvColumns.Default`. `AppSettings.Playlists` is a list, so record equality compares it by reference: tests compare settings with `Assert.Equivalent`.
- **Fake-lossless detection is out of scope for now.** Spotting FLAC transcoded from MP3 needs spectral analysis; don't bolt it onto the probe.
