using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Phone;

public enum PairResult { Paired, WrongCode, NoCode, WeakPin }
public enum EnterResult { Entered, WrongPin, Locked, NotPaired }

/// <summary>Which phone may come in. One phone at a time: a code from the PC's screen pairs it, and its PIN opens every visit. Only hashes
/// are kept. Called from any thread.</summary>
/// <param name="read">The saved pairing, from the Windows Credential Manager.</param>
public sealed class PhoneAccess(Func<string?> read, Action<string> write, Action delete, Func<DateTimeOffset>? clock = null)
{
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10), LockTime = TimeSpan.FromMinutes(15), Idle = TimeSpan.FromMinutes(30), Longest = TimeSpan.FromHours(12);
    public const int CodeLength = 8, CodeTries = 5, PinTries = 5, MostFailures = 15, ShortestPin = 6;
    private const string Letters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // Nothing that reads like something else.
    private const int Rounds = 210_000;

    private sealed record Pairing(string Device, string Salt, string Pin, DateTimeOffset At, int Failures = 0, DateTimeOffset? LockedUntil = null);
    private sealed record Code(string Text, DateTimeOffset Until) { public int Tries; }
    private sealed record Session(DateTimeOffset From) { public DateTimeOffset Seen = From; }

    private readonly Lock gate = new();
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, Session> sessions = [];
    private Pairing? pairing;
    private bool loaded;
    private Code? code;

    /// <summary>A phone was paired or removed. Any thread.</summary>
    public event Action? Changed;

    private Pairing? Current
    {
        get
        {
            if (loaded) return pairing;
            try { pairing = read() is { } saved ? JsonSerializer.Deserialize<Pairing>(saved) : null; }
            catch (JsonException) { pairing = null; }
            loaded = true;
            return pairing;
        }
    }

    public bool IsPaired { get { lock (gate) return Current is not null; } }

    /// <summary>A new code; the one before stops working.</summary>
    public (string Text, DateTimeOffset Until) NewCode()
    {
        lock (gate)
        {
            code = new(RandomNumberGenerator.GetString(Letters, CodeLength), now() + CodeLife);
            return (code.Text, code.Until);
        }
    }
    public void DropCode() { lock (gate) code = null; }

    /// <summary>Pairs the phone that knows the code, in place of the one before.</summary>
    /// <param name="device">The phone's own key from now on.</param>
    public PairResult Pair(string typed, string pin, out string device)
    {
        device = "";
        lock (gate)
        {
            if (code is null || now() >= code.Until) { code = null; return PairResult.NoCode; }
            if (!Same(Normalized(typed), code.Text))
            {
                if (++code.Tries >= CodeTries) code = null;
                return PairResult.WrongCode;
            }
            if (IsWeak(pin)) return PairResult.WeakPin;
            device = Key();
            var salt = Key();
            var next = new Pairing(Hash(device), salt, PinHash(pin, salt), now());
            write(JsonSerializer.Serialize(next));
            (pairing, loaded, code) = (next, true, null);
            sessions.Clear();
        }
        Changed?.Invoke();
        return PairResult.Paired;
    }

    public bool Knows(string? device) { lock (gate) return Current is { } p && device is not null && Same(Hash(device), p.Device); }

    /// <summary>Opens a visit. Five wrong PINs lock the phone out for a quarter of an hour, fifteen in a row remove it.</summary>
    public EnterResult Enter(string? device, string pin, out string session, out int triesLeft)
    {
        (session, triesLeft) = ("", 0);
        bool removed = false;
        lock (gate)
        {
            if (Current is not { } p || device is null || !Same(Hash(device), p.Device)) return EnterResult.NotPaired;
            if (p.LockedUntil > now()) return EnterResult.Locked;
            if (Same(PinHash(pin, p.Salt), p.Pin))
            {
                if (p.Failures > 0) Keep(p with { Failures = 0, LockedUntil = null });
                foreach (var old in sessions.Where(s => IsOver(s.Value)).Select(s => s.Key).ToList()) sessions.Remove(old);
                session = Key();
                sessions[Hash(session)] = new(now());
                return EnterResult.Entered;
            }
            int failures = p.Failures + 1;
            if (failures >= MostFailures) { Remove(); removed = true; }
            else
            {
                bool locks = failures % PinTries == 0;
                Keep(p with { Failures = failures, LockedUntil = locks ? now() + LockTime : null });
                triesLeft = locks ? 0 : PinTries - failures % PinTries;
                return locks ? EnterResult.Locked : EnterResult.WrongPin;
            }
        }
        if (removed) Changed?.Invoke();
        return EnterResult.NotPaired;
    }

    /// <summary>Whether the visit is still open; asking keeps it open.</summary>
    public bool IsOpen(string? device, string? session)
    {
        lock (gate)
        {
            if (session is null || !Knows(device) || !sessions.TryGetValue(Hash(session), out var s)) return false;
            if (IsOver(s)) { sessions.Remove(Hash(session)); return false; }
            s.Seen = now();
            return true;
        }
    }

    /// <summary>The same without keeping it open.</summary>
    public bool HasEnded(string? device, string? session)
    {
        lock (gate) return session is null || !Knows(device) || !sessions.TryGetValue(Hash(session), out var s) || IsOver(s);
    }

    public void Unpair()
    {
        lock (gate) Remove();
        Changed?.Invoke();
    }

    private void Remove() { delete(); (pairing, loaded, code) = (null, true, null); sessions.Clear(); }
    private void Keep(Pairing p) { pairing = p; write(JsonSerializer.Serialize(p)); }
    private bool IsOver(Session s) => now() - s.Seen > Idle || now() - s.From > Longest;

    public static string Normalized(string typed) => new([.. typed.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
    /// <summary>Too short, not digits, one digit over and over, or a run like 123456.</summary>
    public static bool IsWeak(string pin) => pin.Length is < ShortestPin or > 32 || !pin.All(char.IsAsciiDigit)
        || pin.Zip(pin.Skip(1), (a, b) => b - a).Distinct().ToList() is [0 or 1 or -1];
    private static string Key() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    private static string PinHash(string pin, string salt) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(pin.Length > 32 ? "" : pin, Convert.FromHexString(salt), Rounds, HashAlgorithmName.SHA256, 32));
    private static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
