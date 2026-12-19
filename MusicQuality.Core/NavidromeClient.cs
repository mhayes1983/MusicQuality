using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MusicQuality.Core;

/// <summary>Subsonic token sign-in: the password is never sent, only <c>md5(password + salt)</c> with a fresh salt.</summary>
public static class SubsonicAuth
{
    /// <summary>A random salt for one request.</summary>
    public static string NewSalt() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>The lowercase hex MD5 of the UTF-8 password followed by the salt, as the Subsonic API defines it.</summary>
    public static string Token(string password, string salt) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password + salt)));
}

/// <summary>
/// Talks to Navidrome through the Subsonic API. Every call is a form POST, so the sign-in token goes in the body
/// rather than in a URL that proxies and logs might keep. Only <see cref="UpdatePlaylistAsync"/> changes the server.
/// </summary>
public sealed class NavidromeClient(HttpClient http, NavidromeConnection connection) : INavidromeClient
{
    public const string ApiVersion = "1.16.1";
    public const string ClientName = "MusicQuality";

    public async Task PingAsync(CancellationToken cancellationToken = default) =>
        await CallAsync("ping", [], cancellationToken);

    public async Task<IReadOnlyList<NavidromePlaylist>> GetPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("getPlaylists", [], cancellationToken);
        return response.TryGetProperty("playlists", out var playlists)
            ? [.. Items(playlists, "playlist").Select(ReadPlaylist)]
            : [];
    }

    public async Task<NavidromePlaylistDetail> GetPlaylistAsync(string id, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("getPlaylist", [new("id", id)], cancellationToken);
        if (!response.TryGetProperty("playlist", out var playlist))
            throw new NavidromeException($"The server sent no playlist for ID {id}.");
        return new(ReadPlaylist(playlist), [.. Items(playlist, "entry").Select(ReadSong)]);
    }

    public async Task UpdatePlaylistAsync(string playlistId, IReadOnlyList<string> songIds, CancellationToken cancellationToken = default)
    {
        // An empty list would empty the playlist; nothing in this app ever means that.
        if (songIds.Count == 0) throw new ArgumentException("A playlist update needs at least one song.", nameof(songIds));
        await CallAsync("createPlaylist", [new("playlistId", playlistId), .. songIds.Select(id => new KeyValuePair<string, string>("songId", id))],
            cancellationToken);
    }

    public async Task<IReadOnlyList<NavidromeSong>> Search3Async(string query, int songCount = 20, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync("search3",
        [
            new("query", query),
            new("songCount", songCount.ToString(CultureInfo.InvariantCulture)),
            new("artistCount", "0"),
            new("albumCount", "0"),
        ], cancellationToken);
        return response.TryGetProperty("searchResult3", out var result) ? [.. Items(result, "song").Select(ReadSong)] : [];
    }

    /// <summary>Makes one call and returns the inside of <c>subsonic-response</c>. Throws when the server refuses it.</summary>
    private async Task<JsonElement> CallAsync(string method, IReadOnlyList<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        var salt = SubsonicAuth.NewSalt();
        List<KeyValuePair<string, string>> form =
        [
            new("u", connection.Username),
            new("t", SubsonicAuth.Token(connection.Password, salt)),
            new("s", salt),
            new("v", ApiVersion),
            new("c", ClientName),
            new("f", "json"),
            .. parameters,
        ];

        using var content = new FormUrlEncodedContent(form);
        using var response = await http.PostAsync(Endpoint(method), content, cancellationToken);
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var hint = response.StatusCode == HttpStatusCode.NotFound ? " Check the server address." : "";
            throw new NavidromeException(
                $"The server answered {(int)response.StatusCode} {response.ReasonPhrase} to {method}.{hint}");
        }

        // Subsonic JSON is UTF-8 whatever the headers say.
        JsonDocument document;
        try { document = JsonDocument.Parse(Encoding.UTF8.GetString(body)); }
        catch (JsonException ex)
        {
            throw new NavidromeException("The server's answer isn't a Subsonic response. Check the server address.", inner: ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("subsonic-response", out var root)
                || root.ValueKind != JsonValueKind.Object)
            {
                throw new NavidromeException("The server's answer isn't a Subsonic response. Check the server address.");
            }

            if (Text(root, "status") != "ok")
            {
                var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
                var code = error.ValueKind == JsonValueKind.Object ? Number(error, "code") : null;
                var message = (error.ValueKind == JsonValueKind.Object ? Text(error, "message") : null) ?? "no reason given";
                throw new NavidromeException($"Navidrome refused {method}: {message}" + (code is null ? "" : $" (error {code})"), code);
            }
            return root.Clone();
        }
    }

    private Uri Endpoint(string method) => new(connection.ServerUrl.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/rest/" + method);

    /// <summary>A list property, which some servers send as a single object when it holds one item.</summary>
    private static IEnumerable<JsonElement> Items(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
            return [];
        return value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).ToList(),
            JsonValueKind.Object => [value],
            _ => [],
        };
    }

    private static NavidromePlaylist ReadPlaylist(JsonElement p) => new(
        Id: Text(p, "id") ?? "",
        Name: Text(p, "name") ?? "",
        SongCount: Number(p, "songCount") ?? 0,
        Owner: Text(p, "owner"),
        IsReadOnly: Flag(p, "readonly"),
        IsSmart: p.TryGetProperty("validUntil", out var until) && until.ValueKind != JsonValueKind.Null,
        IsPublic: Flag(p, "public"));

    private static NavidromeSong ReadSong(JsonElement s) => new(
        Id: Text(s, "id") ?? "",
        Title: Text(s, "title"),
        Artist: Text(s, "artist"),
        Album: Text(s, "album"),
        Path: Text(s, "path"),
        Suffix: Text(s, "suffix"),
        ContentType: Text(s, "contentType"),
        BitRate: Number(s, "bitRate"),
        SamplingRate: Number(s, "samplingRate"),
        BitDepth: Number(s, "bitDepth"),
        ChannelCount: Number(s, "channelCount"),
        Duration: Number(s, "duration"),
        Size: LongNumber(s, "size"),
        Artists: s.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array
            ? [.. artists.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).Select(a => Text(a, "name")).OfType<string>()]
            : null);

    /// <summary>A string, or a number written as one (some servers send IDs as numbers).</summary>
    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    private static int? Number(JsonElement e, string name) =>
        LongNumber(e, name) is { } n ? (int)Math.Clamp(n, int.MinValue, int.MaxValue) : null;

    private static long? LongNumber(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt64(out var whole)) return whole;
            return v.TryGetDouble(out var real) && double.IsFinite(real) ? (long)Math.Round(real) : null;
        }
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True
            || (v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase)));
}
