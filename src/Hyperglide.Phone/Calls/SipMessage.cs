using System.Globalization;
using System.Security.Cryptography;
using System.Text;
namespace Hyperglide.Phone;

/// <summary>One SIP message, as far as a call out needs it.</summary>
internal sealed class SipMessage
{
    private const int LongestHead = 64 * 1024, LongestBody = 64 * 1024;
    private static readonly Dictionary<string, string> Short = new(StringComparer.OrdinalIgnoreCase)
        { ["v"] = "Via", ["f"] = "From", ["t"] = "To", ["i"] = "Call-ID", ["m"] = "Contact", ["l"] = "Content-Length", ["c"] = "Content-Type", ["k"] = "Supported" };

    public required string First { get; init; }
    public List<(string Name, string Value)> Headers { get; init; } = [];
    public string Body { get; init; } = "";

    /// <summary>0 for a request.</summary>
    public int Status => First.StartsWith("SIP/2.0 ", StringComparison.Ordinal) && First.Length >= 11 && int.TryParse(First.AsSpan(8, 3), NumberStyles.None, CultureInfo.InvariantCulture, out int s) ? s : 0;
    public string Method => Status == 0 ? First.Split(' ')[0] : "";
    public string? this[string name] => Headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
    public IEnumerable<string> All(string name) => Headers.Where(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value);
    public (int Number, string Method) Sequence => this["CSeq"]?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var n, var m] && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? (number, m) : (0, "");

    /// <summary>The address between the angle brackets, or the bare one. The name in quotes before it is the caller's own choice, and may look like an address.</summary>
    public static string Address(string value)
    {
        int open = Outside(value, '<', 0), close = value.IndexOf('>', Math.Max(0, open));
        return open >= 0 && close > open ? value[(open + 1)..close] : value.Split(';')[0].Trim();
    }
    /// <summary>The first such character that isn't in quotes; -1 when there is none.</summary>
    private static int Outside(string value, char wanted, int from)
    {
        bool quoted = false;
        for (int i = from; i < value.Length; i++)
            if (quoted && value[i] == '\\') i++;
            else if (value[i] == '"') quoted = !quoted;
            else if (!quoted && value[i] == wanted) return i;
        return -1;
    }
    public static string? Tag(string? value)
    {
        int after = value?.LastIndexOf('>') ?? -1;
        return value?[(after + 1)..].Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("tag=", StringComparison.OrdinalIgnoreCase))?[4..];
    }
    /// <summary>A header may hold several addresses with commas between them, but not inside brackets or quotes.</summary>
    public static IEnumerable<string> Split(string value)
    {
        int depth = 0, start = 0;
        bool quoted = false;
        for (int i = 0; i < value.Length; i++)
            if (quoted && value[i] == '\\') i++;
            else if (value[i] == '"') quoted = !quoted;
            else if (quoted) { }
            else if (value[i] == '<') depth++;
            else if (value[i] == '>') depth--;
            else if (value[i] == ',' && depth <= 0) { yield return value[start..i].Trim(); start = i + 1; }
        yield return value[start..].Trim();
    }

    public byte[] Encode()
    {
        var text = new StringBuilder(First).Append("\r\n");
        foreach (var (name, value) in Headers) text.Append(name).Append(": ").Append(value).Append("\r\n");
        text.Append("Content-Length: ").Append(Encoding.UTF8.GetByteCount(Body)).Append("\r\n\r\n").Append(Body);
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>The next message; null when the other side has closed.</summary>
    public static async Task<SipMessage?> ReadAsync(Stream stream, CancellationToken cancel)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 4 || head[^1] != '\n' || head[^2] != '\r' || head[^3] != '\n' || head[^4] != '\r')
        {
            if (await stream.ReadAsync(one, cancel).ConfigureAwait(false) == 0) return null;
            if (head.Count == 0 && one[0] is (byte)'\r' or (byte)'\n' && head.Count == 0) continue; // Kept alive with empty lines.
            head.Add(one[0]);
            if (head.Count > LongestHead) throw new InvalidDataException();
        }
        var lines = Encoding.UTF8.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var headers = new List<(string, string)>();
        foreach (var line in lines.Skip(1))
        {
            if (line[0] is ' ' or '\t' && headers.Count > 0) { headers[^1] = (headers[^1].Item1, headers[^1].Item2 + " " + line.Trim()); continue; }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            headers.Add((Short.GetValueOrDefault(name, name), line[(colon + 1)..].Trim()));
        }
        var message = new SipMessage { First = lines[0], Headers = headers };
        if (!int.TryParse(message["Content-Length"] ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out int length) || length > LongestBody) throw new InvalidDataException();
        if (length == 0) return message;
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancel).ConfigureAwait(false);
        return new() { First = message.First, Headers = headers, Body = Encoding.UTF8.GetString(body) };
    }
}

/// <summary>The password is proven, never sent (RFC 7616 and 2617).</summary>
internal static class SipDigest
{
    /// <summary>The answer to the strongest challenge that is understood; null when there is none.</summary>
    public static string? Answer(IEnumerable<string> challenges, string user, string password, string method, string uri, string? clientNonce = null)
    {
        var best = challenges.Where(c => c.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)).Select(c => Parts(c[7..]))
            .Where(p => p.ContainsKey("realm") && p.ContainsKey("nonce") && Hash(p) is not null).OrderByDescending(p => Algorithm(p) == "SHA-256").FirstOrDefault();
        if (best is null) return null;
        var hash = Hash(best)!;
        string realm = best["realm"], nonce = best["nonce"];
        string secret = hash($"{user}:{realm}:{password}"), request = hash($"{method}:{uri}");
        var text = $"Digest username=\"{user}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{uri}\", algorithm={Algorithm(best)}";
        if (best.TryGetValue("qop", out var qop) && qop.Split(',').Any(q => q.Trim() == "auth"))
        {
            var mine = clientNonce ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            text += $", qop=auth, nc=00000001, cnonce=\"{mine}\", response=\"{hash($"{secret}:{nonce}:00000001:{mine}:auth:{request}")}\"";
        }
        else text += $", response=\"{hash($"{secret}:{nonce}:{request}")}\"";
        return best.TryGetValue("opaque", out var opaque) ? text + $", opaque=\"{opaque}\"" : text;
    }

    private static string Algorithm(Dictionary<string, string> p) => p.GetValueOrDefault("algorithm", "MD5").ToUpperInvariant();
    private static Func<string, string>? Hash(Dictionary<string, string> p) => Algorithm(p) switch
    {
        "MD5" => t => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(t))),
        "SHA-256" => t => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(t))),
        _ => null,
    };
    private static Dictionary<string, string> Parts(string text)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int at = 0; at < text.Length;)
        {
            int equals = text.IndexOf('=', at);
            if (equals < 0) break;
            var name = text[at..equals].Trim(' ', ',');
            int end;
            if (equals + 1 < text.Length && text[equals + 1] == '"')
            {
                end = text.IndexOf('"', equals + 2);
                if (end < 0) break;
                parts[name] = text[(equals + 2)..end];
                at = end + 1;
            }
            else
            {
                end = text.IndexOf(',', equals);
                if (end < 0) end = text.Length;
                parts[name] = text[(equals + 1)..end].Trim();
                at = end;
            }
        }
        return parts;
    }
}
