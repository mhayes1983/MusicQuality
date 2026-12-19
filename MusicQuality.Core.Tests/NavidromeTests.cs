using System.Net;
using System.Text;
using MusicQuality.Core;

namespace MusicQuality.Core.Tests;

/// <summary>A Navidrome server in memory. Playlists listed in <see cref="Failing"/> throw when loaded.</summary>
internal sealed class FakeNavidromeClient : INavidromeClient
{
    public List<PlaylistData> Playlists { get; } = [];
    public HashSet<string> Failing { get; } = [];
    public Exception? ListFailure { get; set; }
    public int PlaylistLoads;

    internal sealed record PlaylistData(NavidromePlaylist Playlist, IReadOnlyList<NavidromeSong> Entries);

    public FakeNavidromeClient Add(string id, string name, int songCount, params NavidromeSong[] entries)
    {
        Playlists.Add(new(new NavidromePlaylist(id, name, songCount, Owner: "me"), entries));
        return this;
    }

    public Task PingAsync(CancellationToken cancellationToken = default) =>
        ListFailure is null ? Task.CompletedTask : Task.FromException(ListFailure);

    public Task<IReadOnlyList<NavidromePlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken = default) =>
        ListFailure is null
            ? Task.FromResult<IReadOnlyList<NavidromePlaylist>>([.. Playlists.Select(p => p.Playlist)])
            : Task.FromException<IReadOnlyList<NavidromePlaylist>>(ListFailure);

    public Task<NavidromePlaylistDetail> GetPlaylistAsync(string id, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref PlaylistLoads);
        if (Failing.Contains(id)) return Task.FromException<NavidromePlaylistDetail>(new NavidromeException("Playlist not found", 70));
        var data = Playlists.SingleOrDefault(p => p.Playlist.Id == id);
        return data is null
            ? Task.FromException<NavidromePlaylistDetail>(new NavidromeException("Playlist not found", 70))
            : Task.FromResult(new NavidromePlaylistDetail(data.Playlist, data.Entries));
    }

    /// <summary>Every update sent, in order.</summary>
    public List<(string PlaylistId, IReadOnlyList<string> SongIds)> Updates { get; } = [];
    /// <summary>Updates to these playlists fail.</summary>
    public HashSet<string> FailUpdates { get; } = [];
    /// <summary>Updates to these playlists are taken, but the server keeps only the first song.</summary>
    public HashSet<string> MangleUpdates { get; } = [];

    /// <summary>Every song the server has held, so a song taken out of every playlist can still be put back.</summary>
    private readonly Dictionary<string, NavidromeSong> known = [];

    /// <summary>Replaces the playlist's songs, looking each ID up among every song the server has held.</summary>
    public Task UpdatePlaylistAsync(string playlistId, IReadOnlyList<string> songIds, CancellationToken cancellationToken = default)
    {
        Updates.Add((playlistId, songIds));
        if (FailUpdates.Contains(playlistId)) return Task.FromException(new NavidromeException("Not authorized", 50));

        foreach (var song in Playlists.SelectMany(p => p.Entries).Concat(Library)) known.TryAdd(song.Id, song);
        var songs = songIds.Select(id => known[id]).ToList();
        if (MangleUpdates.Contains(playlistId)) songs = songs.Take(1).ToList();
        var index = Playlists.FindIndex(p => p.Playlist.Id == playlistId);
        Playlists[index] = new(Playlists[index].Playlist with { SongCount = songs.Count }, songs);
        return Task.CompletedTask;
    }

    /// <summary>Every song search3 can find. The fake returns them all: narrowing them down is the matcher's job.</summary>
    public List<NavidromeSong> Library { get; } = [];
    public List<string> Searches { get; } = [];
    /// <summary>Queries containing this text fail.</summary>
    public string? FailSearchesFor { get; set; }

    public Task<IReadOnlyList<NavidromeSong>> Search3Async(string query, int songCount = 20, CancellationToken cancellationToken = default)
    {
        lock (Searches) Searches.Add(query);
        return FailSearchesFor is not null && query.Contains(FailSearchesFor, StringComparison.Ordinal)
            ? Task.FromException<IReadOnlyList<NavidromeSong>>(new HttpRequestException("Connection reset"))
            : Task.FromResult<IReadOnlyList<NavidromeSong>>([.. Library.Take(songCount)]);
    }
}

public class NavidromeSongMappingTests
{
    [Fact]
    public void Mp3IsLossyWithItsDetails()
    {
        var info = new NavidromeSong("s1", Title: "Song", Artist: "Artist", Album: "Album", Path: "/music/Artist/Album/01 Song.mp3",
            Suffix: "mp3", BitRate: 192, SamplingRate: 44100, BitDepth: 16, ChannelCount: 2, Duration: 245, Size: 5_000_000).ToAudioInfo();

        Assert.Equal("MP3", info.Format);
        Assert.False(info.IsLossless);
        Assert.Equal(192, info.BitrateKbps);
        Assert.Equal(44100, info.SampleRateHz);
        Assert.Null(info.BitDepth); // lossy files have none, whatever the server says
        Assert.Equal(2, info.Channels);
        Assert.Equal(TimeSpan.FromSeconds(245), info.Duration);
        Assert.Equal(5_000_000, info.SizeBytes);
        Assert.Equal("/music/Artist/Album/01 Song.mp3", info.Path);
        Assert.Equal(("Artist", "Album", "Song"), (info.Artist, info.Album, info.Title));
        Assert.True(info.IsReadable);
    }

    [Fact]
    public void FlacIsLosslessWithBitDepth()
    {
        var info = new NavidromeSong("s2", Path: "/music/a.flac", Suffix: "flac", BitRate: 900, SamplingRate: 96000, BitDepth: 24).ToAudioInfo();

        Assert.Equal("FLAC", info.Format);
        Assert.True(info.IsLossless);
        Assert.Equal(24, info.BitDepth);
        Assert.Equal(96000, info.SampleRateHz);
    }

    [Theory]
    [InlineData(256, "AAC", false)]
    [InlineData(320, "AAC", false)]
    [InlineData(850, "ALAC", true)]
    [InlineData(0, "AAC", false)] // unknown bitrate keeps the AAC default
    public void M4aIsAacUnlessItsBitrateIsLossless(int kbps, string format, bool lossless)
    {
        var info = new NavidromeSong("s3", Path: "/music/a.m4a", Suffix: "m4a", BitRate: kbps, BitDepth: 16).ToAudioInfo();

        Assert.Equal(format, info.Format);
        Assert.Equal(lossless, info.IsLossless);
        Assert.Equal(lossless ? 16 : null, info.BitDepth);
    }

    [Fact]
    public void ZeroAndMissingValuesAreUnknown()
    {
        var info = new NavidromeSong("s4", Path: "/music/b.flac", Suffix: "flac", BitRate: 0, SamplingRate: 0, BitDepth: 0, ChannelCount: 0, Duration: 0, Size: 0)
            .ToAudioInfo();

        Assert.Null(info.BitrateKbps);
        Assert.Null(info.SampleRateHz);
        Assert.Null(info.BitDepth);
        Assert.Null(info.Channels);
        Assert.Equal(TimeSpan.Zero, info.Duration);
        Assert.Equal(0, info.SizeBytes);
        // Unknown values are never flagged.
        Assert.Empty(QualityEvaluator.Evaluate(info, new() { MinSampleRateHz = 44100, MinBitDepth = 16 }));
    }

    [Fact]
    public void NoSuffixFallsBackToThePathAndNoPathToTheTitle()
    {
        Assert.Equal("Opus", new NavidromeSong("s5", Path: "/music/c.opus").ToAudioInfo().Format);

        var untagged = new NavidromeSong("s6", Title: "Only a title", Suffix: "mp3").ToAudioInfo();
        Assert.Equal("Only a title.mp3", untagged.Path);
        Assert.Equal("Only a title", untagged.DisplaySong);
    }

    [Fact]
    public void DsdReportsNoBitDepth()
    {
        var info = new NavidromeSong("s7", Path: "/music/d.dsf", Suffix: "dsf", BitDepth: 1).ToAudioInfo();
        Assert.True(info.IsLossless);
        Assert.Null(info.BitDepth);
    }
}

public class NavidromeScanTests
{
    private static NavidromeSong Mp3(string id, int kbps) =>
        new(id, Title: id, Artist: "Artist", Path: $"/music/{id}.mp3", Suffix: "mp3", BitRate: kbps, SamplingRate: 44100);

    private static LibraryScanner Scanner() => new(new ThrowingProbe());

    /// <summary>A Navidrome scan must never open a file.</summary>
    private sealed class ThrowingProbe : IAudioProbe
    {
        public AudioInfo Probe(string path) => throw new InvalidOperationException("A Navidrome scan probed " + path);
    }

    [Fact]
    public async Task SongsInSeveralPlaylistsAreCheckedOnceAndNameThemAll()
    {
        var client = new FakeNavidromeClient()
            .Add("p1", "Rock", 2, Mp3("low", 128), Mp3("high", 320))
            .Add("p2", "Mix", 1, Mp3("low", 128));

        var summary = await Scanner().ScanNavidromeAsync(client, ["p1", "p2"], new() { MinBitrateKbps = 256 });

        Assert.Equal(2, summary.Scanned);
        Assert.Equal(0, summary.Missing);
        var row = Assert.Single(summary.Flagged);
        Assert.Equal("/music/low.mp3", row.Info.Path);
        Assert.Equal(["Rock", "Mix"], row.Playlists);
        Assert.Equal("low", row.Navidrome!.SongId);
        Assert.Equal([new NavidromePlaylistRef("p1", "Rock"), new NavidromePlaylistRef("p2", "Mix")], row.Navidrome.Playlists);
    }

    [Fact]
    public async Task SongsTheServerLeftOutAreCountedPerPlaylistNotListed()
    {
        var client = new FakeNavidromeClient()
            .Add("p1", "Rock", 5, Mp3("a", 128), Mp3("b", 128))
            .Add("p2", "Mix", 1, Mp3("c", 128));

        var summary = await Scanner().ScanNavidromeAsync(client, ["p1", "p2"], new() { MinBitrateKbps = 256, IncludeMissing = true });

        Assert.Equal(3, summary.Missing);
        Assert.Equal([new PlaylistShortfall("Rock", 3)], summary.MissingByPlaylist);
        Assert.Equal(3, summary.Flagged.Count);
        Assert.DoesNotContain(summary.Flagged, r => r.Reasons.Contains("Not found"));
    }

    [Fact]
    public async Task APlaylistThatFailsIsSkippedAndNamed()
    {
        var client = new FakeNavidromeClient()
            .Add("p1", "Rock", 1, Mp3("a", 128))
            .Add("p2", "Broken", 1, Mp3("b", 128));
        client.Failing.Add("p2");

        var summary = await Scanner().ScanNavidromeAsync(client, ["p1", "p2", "gone"], new() { MinBitrateKbps = 256 });

        Assert.Equal(["Broken", "Playlist gone (no longer on the server)"], summary.SkippedPlaylists);
        Assert.Single(summary.Flagged);
        Assert.False(summary.Cancelled);
    }

    [Fact]
    public async Task UnreadableCheckDoesNotApply()
    {
        var client = new FakeNavidromeClient().Add("p1", "Rock", 1, Mp3("a", 320));

        var summary = await Scanner().ScanNavidromeAsync(client, ["p1"], new() { IncludeUnreadable = true, IncludeMissing = true });

        Assert.Empty(summary.Flagged);
        Assert.Equal(0, summary.Unreadable);
    }

    [Fact]
    public async Task AServerThatRefusesTheSignInFailsTheScan()
    {
        var client = new FakeNavidromeClient { ListFailure = new NavidromeException("Wrong username or password", 40) };

        var ex = await Assert.ThrowsAsync<NavidromeException>(() => Scanner().ScanNavidromeAsync(client, ["p1"], new() { MinBitrateKbps = 256 }));
        Assert.Equal(40, ex.Code);
    }

    [Fact]
    public async Task ProgressCountsTheSongs()
    {
        var client = new FakeNavidromeClient().Add("p1", "Rock", 3, Mp3("a", 128), Mp3("b", 320));
        var reports = new List<ScanProgress>();

        await Scanner().ScanNavidromeAsync(client, ["p1"], new() { MinBitrateKbps = 256 }, progress: new SyncProgress(reports.Add));

        var last = reports[^1];
        Assert.Equal((2, 2, 1, 1, true), (last.Found, last.Scanned, last.Flagged, last.Missing, last.ListingDone));
    }

    private sealed class SyncProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            lock (this) report(value);
        }
    }
}

public class NavidromeClientTests
{
    /// <summary>Answers every request with a fixed body and keeps what was sent.</summary>
    private sealed class FakeHandler(string body, HttpStatusCode status = HttpStatusCode.OK, string contentType = "application/json") : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            return new HttpResponseMessage(status) { Content = content };
        }
    }

    private static (NavidromeClient, FakeHandler) Client(string body, HttpStatusCode status = HttpStatusCode.OK, string contentType = "application/json")
    {
        var handler = new FakeHandler(body, status, contentType);
        var connection = new NavidromeConnection(new Uri("http://192.168.1.195:30043/"), "me", "sesame");
        return (new NavidromeClient(new HttpClient(handler), connection), handler);
    }

    private const string Ok = """{"subsonic-response":{"status":"ok","version":"1.16.1"}}""";

    [Fact]
    public void TokenIsTheMd5OfPasswordAndSalt()
    {
        // The example in the Subsonic API documentation.
        Assert.Equal("26719a1196d2a940705a59634eb18eab", SubsonicAuth.Token("sesame", "c19b2d"));
    }

    [Fact]
    public void EachSaltIsNew()
    {
        var a = SubsonicAuth.NewSalt();
        Assert.True(a.Length >= 6);
        Assert.NotEqual(a, SubsonicAuth.NewSalt());
    }

    [Fact]
    public async Task SignsInWithATokenInAFormBodyNotTheUrl()
    {
        var (client, handler) = Client(Ok);

        await client.PingAsync();
        await client.PingAsync();

        var (method, uri, body) = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("http://192.168.1.195:30043/rest/ping", uri.ToString());
        var form = body.Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal(("me", "1.16.1", "MusicQuality", "json"), (form["u"], form["v"], form["c"], form["f"]));
        Assert.Equal(SubsonicAuth.Token("sesame", form["s"]), form["t"]);
        Assert.False(form.ContainsKey("p"));
        Assert.DoesNotContain("sesame", body);
        Assert.NotEqual(handler.Requests[0].Body, handler.Requests[1].Body); // a fresh salt each time
    }

    [Fact]
    public async Task AFailedStatusThrowsTheServersReason()
    {
        var (client, _) = Client("""{"subsonic-response":{"status":"failed","error":{"code":40,"message":"Wrong username or password"}}}""");

        var ex = await Assert.ThrowsAsync<NavidromeException>(() => client.PingAsync());

        Assert.Equal(40, ex.Code);
        Assert.Contains("Wrong username or password", ex.Message);
    }

    [Theory]
    [InlineData("<html>Login</html>", HttpStatusCode.OK)]
    [InlineData("Not found", HttpStatusCode.NotFound)]
    public async Task AnAnswerThatIsNotSubsonicThrowsClearly(string body, HttpStatusCode status)
    {
        var (client, _) = Client(body, status, "text/html");

        var ex = await Assert.ThrowsAsync<NavidromeException>(() => client.PingAsync());
        Assert.Contains("Check the server address", ex.Message);
    }

    [Fact]
    public async Task ReadsPlaylistsWithTheirFlags()
    {
        var (client, _) = Client("""
            {"subsonic-response":{"status":"ok","playlists":{"playlist":[
              {"id":"a1","name":"Rock","songCount":12,"owner":"me","public":false,"readonly":false},
              {"id":"a2","name":"Recently added","songCount":50,"owner":"me","readonly":true,"validUntil":"2026-12-19T10:00:00Z"},
              {"id":"a3","name":"Bob's","songCount":3,"owner":"bob","public":true,"readonly":true}
            ]}}}
            """);

        var playlists = await client.GetPlaylistsAsync();

        Assert.Equal(new NavidromePlaylist("a1", "Rock", 12, "me"), playlists[0]);
        Assert.True(playlists[1].IsSmart);
        Assert.True(playlists[1].IsReadOnly);
        Assert.False(playlists[2].IsOwnedBy("me"));
        Assert.True(playlists[2].IsPublic);
    }

    [Fact]
    public async Task ReadsAPlaylistsSongsAsUtf8WhateverTheHeaderSays()
    {
        var (client, handler) = Client("""
            {"subsonic-response":{"status":"ok","playlist":{"id":"a1","name":"Café","songCount":2,"entry":[
              {"id":"s1","title":"Déjà vu","artist":"Beyoncé","album":"B'Day","path":"/music/Beyoncé/Déjà vu.mp3","suffix":"mp3",
               "bitRate":128,"samplingRate":44100,"bitDepth":0,"channelCount":2,"duration":240,"size":3840000}
            ]}}}
            """, contentType: "application/json; charset=iso-8859-1");

        var detail = await client.GetPlaylistAsync("a1");

        Assert.Contains("id=a1", handler.Requests[0].Body);
        Assert.Equal("Café", detail.Playlist.Name);
        Assert.Equal(2, detail.Playlist.SongCount);
        var song = Assert.Single(detail.Entries);
        Assert.Equal(new NavidromeSong("s1", "Déjà vu", "Beyoncé", "B'Day", "/music/Beyoncé/Déjà vu.mp3", "mp3", null, 128, 44100, 0, 2, 240, 3840000), song);
    }

    [Fact]
    public async Task EmptyListsAndNumericIdsAreRead()
    {
        var (client, _) = Client("""{"subsonic-response":{"status":"ok","playlists":{}}}""");
        Assert.Empty(await client.GetPlaylistsAsync());

        (client, _) = Client("""{"subsonic-response":{"status":"ok","searchResult3":{"song":{"id":42,"title":"One","suffix":"flac"}}}}""");
        var song = Assert.Single(await client.Search3Async("One"));
        Assert.Equal("42", song.Id);
    }

    [Fact]
    public async Task SearchSendsItsCountsAndReadsTheArtistList()
    {
        var (client, handler) = Client("""
            {"subsonic-response":{"status":"ok","searchResult3":{"song":[
              {"id":"s1","title":"Song","artist":"A • B","artists":[{"id":"x","name":"A"},{"id":"y","name":"B"}],"suffix":"flac"}
            ]}}}
            """);

        var song = Assert.Single(await client.Search3Async("Song A", 100));

        Assert.Contains("query=Song+A", handler.Requests[0].Body);
        Assert.Contains("songCount=100", handler.Requests[0].Body);
        Assert.Contains("albumCount=0", handler.Requests[0].Body);
        Assert.Equal(["A", "B"], song.Artists!);
    }

    [Fact]
    public async Task UpdateSendsThePlaylistAndEverySongInOrderInTheBody()
    {
        var (client, handler) = Client(Ok);

        await client.UpdatePlaylistAsync("pl 1", ["b", "a", "c"]);

        var (method, uri, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("http://192.168.1.195:30043/rest/createPlaylist", uri.ToString());
        Assert.Contains("playlistId=pl+1", body);
        Assert.Contains("songId=b&songId=a&songId=c", body);
    }

    [Fact]
    public async Task UpdateNeverEmptiesAPlaylist()
    {
        var (client, handler) = Client(Ok);

        await Assert.ThrowsAsync<ArgumentException>(() => client.UpdatePlaylistAsync("p", []));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UpdateRefusedByTheServerThrows()
    {
        var (client, _) = Client("""{"subsonic-response":{"status":"failed","error":{"code":50,"message":"not authorized"}}}""");

        var ex = await Assert.ThrowsAsync<NavidromeException>(() => client.UpdatePlaylistAsync("p", ["a"]));
        Assert.Equal(50, ex.Code);
    }

    [Fact]
    public async Task KeepsAPathUnderTheServerAddress()
    {
        var handler = new FakeHandler(Ok);
        var client = new NavidromeClient(new HttpClient(handler), new(new Uri("https://example.com/navidrome"), "me", "pw"));

        await client.PingAsync();

        Assert.Equal("https://example.com/navidrome/rest/ping", handler.Requests[0].Uri.ToString());
    }
}

public class NavidromeAddressTests
{
    [Theory]
    [InlineData("http://192.168.1.195:30043")]
    [InlineData("192.168.1.195:30043")]
    [InlineData("http://10.0.0.5:4533")]
    [InlineData("http://172.20.1.1")]
    [InlineData("http://localhost:4533")]
    [InlineData("http://truenas:30043")]
    [InlineData("http://truenas.local:30043")]
    [InlineData("http://music.home.arpa")]
    [InlineData("http://100.101.102.103")]
    [InlineData("http://[fd00::1]:4533")]
    [InlineData("https://music.example.com")]
    public void LocalOrHttpsAddressesNeedNoWarning(string text)
    {
        var uri = NavidromeAddress.Parse(text, out var problem);
        Assert.Null(problem);
        Assert.NotNull(uri);
        Assert.Null(NavidromeAddress.Warning(uri));
    }

    [Theory]
    [InlineData("http://music.example.com")]
    [InlineData("http://8.8.8.8:4533")]
    [InlineData("http://172.32.0.1")]
    public void PlainHttpOverTheInternetIsWarned(string text)
    {
        var uri = NavidromeAddress.Parse(text, out _)!;
        Assert.NotNull(NavidromeAddress.Warning(uri));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://192.168.1.1")]
    [InlineData("http://192.168.1.1/?u=me")]
    [InlineData("http://")]
    public void BadAddressesSaySo(string text)
    {
        Assert.Null(NavidromeAddress.Parse(text, out var problem));
        Assert.NotNull(problem);
    }
}

public class PasswordProtectorTests
{
    [Fact]
    public void RoundTripsAndIsNotPlainText()
    {
        var stored = PasswordProtector.Protect("s3cret-pässword");

        Assert.DoesNotContain("s3cret", stored);
        Assert.DoesNotContain("s3cret", Encoding.UTF8.GetString(Convert.FromBase64String(stored)));
        Assert.Equal("s3cret-pässword", PasswordProtector.Unprotect(stored));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    public void DamagedOrMissingGivesNull(string? stored) => Assert.Null(PasswordProtector.Unprotect(stored));
}
