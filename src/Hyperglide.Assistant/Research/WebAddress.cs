using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Research;

/// <summary>Which addresses may be read: public pages only, nothing on this PC or in its network.</summary>
internal static partial class WebAddress
{
    public const int Longest = 2000;

    /// <summary>Of http and https, without a name, a password or a port of its own. Throws ToolException.</summary>
    public static Uri Checked(string text)
    {
        text = text.Trim();
        if (text.Length > Longest) throw new ToolException("the address is too long");
        if (!text.Contains("://", StringComparison.Ordinal) && Bare().IsMatch(text)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) throw new ToolException("that is no web address");
        return Checked(uri);
    }
    public static Uri Checked(Uri uri)
    {
        // Some broken names are noticed only when they are looked at; a site may send one on purpose.
        try { return Judged(uri); } catch (UriFormatException) { throw new ToolException("that is no web address"); }
    }
    private static Uri Judged(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) throw new ToolException("only http and https addresses can be read");
        if (uri.UserInfo.Length > 0) throw new ToolException("an address with a name or a password in it is not opened");
        if (!uri.IsDefaultPort) throw new ToolException("only the usual web ports can be used");
        if (uri.AbsoluteUri.Length > Longest) throw new ToolException("the address is too long");
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        // Decimal and hexadecimal forms are written out by Uri already.
        bool isNumber = IPAddress.TryParse(host.Trim('[', ']'), out var ip);
        if (isNumber ? !IsPublic(ip!) : !host.Contains('.') || Inner.Any(i => host == i[1..] || host.EndsWith(i, StringComparison.Ordinal))) throw NotPublic();
        return uri.Fragment.Length == 0 ? uri : new UriBuilder(uri) { Fragment = "" }.Uri;
    }
    private static readonly string[] Inner = [".localhost", ".local", ".localdomain", ".internal", ".intranet", ".lan", ".home", ".corp", ".private", ".home.arpa", ".onion", ".test", ".invalid"];
    public static ToolException NotPublic() => new("that address is on this PC or in a private network, which is never read");

    /// <summary>The same page by either protocol and however its signs are written, so that it is known again.</summary>
    public static string Key(Uri uri) => uri.IdnHost.TrimEnd('.').ToLowerInvariant() + Uri.UnescapeDataString(uri.PathAndQuery);
    public static string Site(Uri uri) => uri.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.IdnHost[4..] : uri.IdnHost;

    /// <summary>Those written in a text of the user.</summary>
    public static IEnumerable<Uri> In(string text)
    {
        foreach (Match m in Written().Matches(text.Length > 20_000 ? text[..20_000] : text))
        {
            Uri uri;
            try { uri = Checked(m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '"', '\'', '”', '»', '>')); } catch (ToolException) { continue; }
            yield return uri;
        }
    }
    [GeneratedRegex(@"(?<![\w@./-])(?:https?://[^\s<>""“”„»]+|(?:[a-z0-9-]+\.)+[a-z]{2,24}(?:/[^\s<>""“”„»]*)?(?![\w@]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Written();
    [GeneratedRegex(@"^(?:[\p{L}\p{N}-]+\.)+\p{L}{2,24}(?:[/?].*)?$")] private static partial Regex Bare();

    /// <summary>On this PC or beside it, though its number is a public one: with IPv6 every device at home has such a number, and a site sees that of its reader.</summary>
    public static bool IsNear(IPAddress ip, IEnumerable<IPAddress> mine)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return mine.Any(m => m.AddressFamily == ip.AddressFamily && (ip.AddressFamily == AddressFamily.InterNetworkV6 ? m.GetAddressBytes().AsSpan(0, 8).SequenceEqual(ip.GetAddressBytes().AsSpan(0, 8)) : m.Equals(ip)));
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return !(b[0] is 0 or 10 or 127 or >= 224
                || b[0] == 100 && b[1] is >= 64 and < 128 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168
                || b[0] == 192 && b[1] == 0 && b[2] is 0 or 2 || b[0] == 192 && b[1] == 88 && b[2] == 99
                || b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100) || b[0] == 203 && b[1] == 0 && b[2] == 113);
        if (ip.AddressFamily != AddressFamily.InterNetworkV6 || ip.ScopeId != 0) return false;
        // A provider without IPv4 reaches it through 64:ff9b::/96: what counts is the address inside.
        if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0) return IsPublic(new IPAddress(b.AsSpan(12)));
        // Only what is given out for the internet; not the ranges in it that lead elsewhere: 2001::/23 (Teredo and the like), examples, 6to4.
        return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x01 && b[2] < 2) && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) && !(b[0] == 0x20 && b[1] == 0x02) && !(b[0] == 0x3f && b[1] == 0xff && b[2] < 0x10);
    }
}
