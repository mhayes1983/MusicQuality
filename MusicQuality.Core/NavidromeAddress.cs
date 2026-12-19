using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MusicQuality.Core;

/// <summary>Reads the server address typed in the window, and says when it isn't safe to send a sign-in over.</summary>
public static class NavidromeAddress
{
    /// <summary>
    /// Turns what was typed into a server address. A bare <c>host:port</c> gets <c>http://</c>. Returns null and sets
    /// <paramref name="problem"/> when it isn't an http or https address.
    /// </summary>
    public static Uri? Parse(string? text, out string? problem)
    {
        problem = null;
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            problem = "Enter the Navidrome server address.";
            return null;
        }
        if (!trimmed.Contains("://", StringComparison.Ordinal))
            trimmed = "http://" + trimmed;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            problem = "The Navidrome address should look like http://192.168.1.10:4533 or https://music.example.com.";
            return null;
        }
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            problem = "Leave anything after ? or # out of the Navidrome address.";
            return null;
        }
        return uri;
    }

    /// <summary>
    /// A warning for an address whose sign-in could be read on the way: plain http to a host that isn't on the local
    /// network. Null for https, and for http to a private address, where the user has chosen to allow it.
    /// </summary>
    public static string? Warning(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp && !IsLocal(uri.Host)
            ? "This address isn't on your local network and doesn't use https, so your sign-in and music list could be read on the way."
            : null;

    /// <summary>
    /// True for loopback, private (10/8, 172.16/12, 192.168/16), link-local and shared (100.64/10, used by Tailscale)
    /// addresses, IPv6 unique-local and link-local ones, and names that only resolve on a LAN: single-label names
    /// such as <c>truenas</c>, and <c>.local</c>, <c>.lan</c>, <c>.home.arpa</c>, <c>.internal</c> names.
    /// </summary>
    public static bool IsLocal(string host)
    {
        var bare = host.Trim('[', ']').TrimEnd('.');
        if (IPAddress.TryParse(bare, out var address))
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return true;
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
                return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127);
        }

        var name = bare.ToLowerInvariant();
        return name == "localhost"
            || !name.Contains('.')
            || name.EndsWith(".localhost", StringComparison.Ordinal)
            || name.EndsWith(".local", StringComparison.Ordinal)
            || name.EndsWith(".lan", StringComparison.Ordinal)
            || name.EndsWith(".home.arpa", StringComparison.Ordinal)
            || name.EndsWith(".internal", StringComparison.Ordinal);
    }
}

/// <summary>
/// Keeps a remembered password encrypted with Windows DPAPI for the current user, so the settings file alone can't
/// give it away: another user, or a copy on another PC, can't decrypt it.
/// </summary>
public static class PasswordProtector
{
    private static readonly byte[] Entropy = "MusicQuality.Navidrome"u8.ToArray();

    /// <summary>The password encrypted for this Windows user, as base64.</summary>
    public static string Protect(string password)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Passwords can only be remembered on Windows.");
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser));
    }

    /// <summary>The password back, or null when there is none or it can't be decrypted (another user's, or damaged).</summary>
    public static string? Unprotect(string? protectedPassword)
    {
        if (string.IsNullOrEmpty(protectedPassword) || !OperatingSystem.IsWindows())
            return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedPassword), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
