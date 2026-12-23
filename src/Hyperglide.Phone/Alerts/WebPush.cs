using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Phone;

/// <summary>Where the phone's page can be reached while it is closed, as its browser gave it.</summary>
public sealed record PushTarget(string Endpoint, string P256dh, string Auth)
{
    private static readonly string[] Services = [".push.apple.com", ".googleapis.com", ".push.services.mozilla.com"];
    /// <summary>Only the browsers' own services: this PC must not be sent anywhere else.</summary>
    public bool IsValid => Uri.TryCreate(Endpoint, UriKind.Absolute, out var u) && u is { Scheme: "https", IsDefaultPort: true, UserInfo: "" } && Services.Any(s => u.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase))
        && Endpoint.Length < 1000 && WebPush.Decode(P256dh) is { Length: 65 } key && key[0] == 4 && WebPush.Decode(Auth) is { Length: 16 };
}

/// <summary>A notification for the phone through the browser's push service, encrypted so that only the phone can read it (RFC 8291, 8188, 8292).</summary>
internal sealed class WebPush(string privateKey, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly HttpClient http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly ECDsa signer = Signer(privateKey);

    public static string NewKey() { using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256); return Convert.ToBase64String(k.ExportPkcs8PrivateKey()); }
    private static ECDsa Signer(string key) { var k = ECDsa.Create(); k.ImportPkcs8PrivateKey(Convert.FromBase64String(key), out _); return k; }
    public string PublicKey => Base64Url.EncodeToString(Point(signer.ExportParameters(false).Q));

    private static byte[] Point(ECPoint q) => [4, .. q.X!, .. q.Y!];
    internal static byte[]? Decode(string text) { try { return Base64Url.DecodeFromChars(text); } catch (FormatException) { return null; } }

    internal static byte[] Encrypt(ReadOnlySpan<byte> text, PushTarget target, ECDiffieHellman mine, byte[] salt)
    {
        byte[] theirs = Decode(target.P256dh)!, own = Point(mine.PublicKey.ExportParameters().Q);
        using var other = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = theirs[1..33], Y = theirs[33..65] } });
        var shared = mine.DeriveRawSecretAgreement(other.PublicKey);
        var input = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, Decode(target.Auth), [.. "WebPush: info\0"u8, .. theirs, .. own]);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        byte[] plain = [.. text, 2];
        var body = new byte[16 + 4 + 1 + 65 + plain.Length + 16];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16), 4096);
        body[20] = 65;
        own.CopyTo(body, 21);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, body.AsSpan(86, plain.Length), body.AsSpan(86 + plain.Length));
        return body;
    }

    internal string Token(string endpoint, DateTimeOffset now)
    {
        // Whoever runs the service could write to "sub"; nobody's address is given away for that.
        var claims = JsonSerializer.SerializeToUtf8Bytes(new { aud = new Uri(endpoint).GetLeftPart(UriPartial.Authority), exp = now.AddHours(12).ToUnixTimeSeconds(), sub = "mailto:nobody@example.com" });
        var text = Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8) + "." + Base64Url.EncodeToString(claims);
        return text + "." + Base64Url.EncodeToString(signer.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256));
    }

    /// <summary>Null: the phone no longer takes notifications there.</summary>
    public async Task<bool?> SendAsync(PushTarget target, string title, string body, string page)
    {
        if (!target.IsValid) return null;
        // Safari shows this form even when the page's own worker is gone.
        var text = JsonSerializer.SerializeToUtf8Bytes(new { web_push = 8030, notification = new { title, body, navigate = page, silent = false } }, JsonSerializerOptions.Web);
        using var mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var request = new HttpRequestMessage(HttpMethod.Post, target.Endpoint) { Content = new ByteArrayContent(Encrypt(text, target, mine, RandomNumberGenerator.GetBytes(16))) };
        request.Content.Headers.ContentType = new("application/notification+json");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.Authorization = new AuthenticationHeaderValue("vapid", $"t={Token(target.Endpoint, DateTimeOffset.UtcNow)}, k={PublicKey}");
        request.Headers.Add("TTL", "43200");
        request.Headers.Add("Urgency", "high");
        try
        {
            using var answer = await http.SendAsync(request).ConfigureAwait(false);
            return answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone ? null : answer.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    public void Dispose() { http.Dispose(); signer.Dispose(); }
}
