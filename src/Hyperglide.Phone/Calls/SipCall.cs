using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
namespace Hyperglide.Phone;

/// <summary>One call out over Linphone's free service: rings, carries the sound both ways, hangs up. Everything goes through one encrypted connection,
/// the sound encrypted beside it.</summary>
internal sealed class SipCall(string account, string password, string callee)
{
    public const string Domain = "sip.linphone.org";
    private readonly string callId = Token(12), fromTag = Token(5);
    private readonly SemaphoreSlim writing = new(1, 1);

    public Func<CancellationToken, Task<(Stream Stream, IPEndPoint Local)>> Connect { get; init; } = ConnectAsync;
    public string? StunServer { get; init; } = "stun.linphone.org";
    /// <summary>A phone that has to be woken by a push rings a few seconds later.</summary>
    public TimeSpan RingFor { get; init; } = TimeSpan.FromSeconds(40);
    public TimeSpan StayOpen { get; init; } = TimeSpan.FromSeconds(25);
    /// <summary>The phone rings. Any thread.</summary>
    public Action? OnRinging { get; init; }
    public Action? OnAnswered { get; init; }
    /// <summary>For whoever has to find out why it went wrong; never holds the password.</summary>
    public string Detail { get; private set; } = "";
    /// <summary>Whether sound came back from the phone: then the way between the two is open.</summary>
    public bool HeardPhone { get; private set; }

    private bool answered;

    private static string Token(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));

    internal static async Task<(Stream, IPEndPoint)> ConnectAsync(CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(Domain, 5061, cancel).ConfigureAwait(false);
            var secure = new SslStream(new NetworkStream(socket, true));
            await secure.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = Domain }, cancel).ConfigureAwait(false);
            return (secure, (IPEndPoint)socket.LocalEndPoint!);
        }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>"Signal=5" (application/dtmf-relay), or the key alone (application/dtmf).</summary>
    internal static char? PressedKey(string body)
    {
        var line = body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Signal", StringComparison.OrdinalIgnoreCase)) ?? body.Trim();
        var key = line[(line.IndexOf('=') + 1)..].Trim();
        return key.Length == 1 && "0123456789*#".Contains(key[0]) ? key[0] : null;
    }

    public async Task<CallResult> RunAsync(CallLine line, CancellationToken cancel)
    {
        try
        {
            using var starting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            starting.CancelAfter(TimeSpan.FromSeconds(12));
            var (stream, local) = await Connect(starting.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var sound = new CallSound(local.Address);
                if (StunServer is { } server) await sound.FindAddressAsync(server, 3478, starting.Token).ConfigureAwait(false);
                return await DialAsync(stream, local, sound, line, cancel).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return CallResult.Cancelled; }
        catch (Exception e) when (e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException or InvalidDataException)
        {
            Detail = e.GetType().Name;
            return answered ? CallResult.Answered : CallResult.Unreachable; // It broke off later.
        }
        finally { line.End(); }
    }

    private async Task<CallResult> DialAsync(Stream stream, IPEndPoint local, CallSound sound, CallLine line, CancellationToken cancel)
    {
        var uri = $"sip:{callee}@{Domain}";
        string Contact() => $"<sip:{account}@{local};transport=tls>";
        string Via(string branch) => $"SIP/2.0/TLS {local};branch={branch};rport;alias";
        string from = $"\"Jarvis\" <sip:{account}@{Domain}>;tag={fromTag}", to = $"<{uri}>", offer = sound.Offer();
        SipMessage Request(string method, string target, string branch, int number, string toValue, IEnumerable<(string, string)>? more = null, string body = "") => new()
        {
            First = $"{method} {target} SIP/2.0", Body = body,
            Headers = [("Via", Via(branch)), ("Max-Forwards", "70"), ("From", from), ("To", toValue), ("Call-ID", callId), ("CSeq", $"{number} {method}"), ("User-Agent", "Hyperglide"), .. more ?? []],
        };
        Task Send(SipMessage message) => WriteAsync(message.Encode());
        async Task WriteAsync(byte[] bytes)
        {
            await writing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await stream.WriteAsync(bytes, limit.Token).ConfigureAwait(false);
                await stream.FlushAsync(limit.Token).ConfigureAwait(false);
            }
            finally { writing.Release(); }
        }
        int sequence = 1;
        var branch = "z9hG4bK" + Token(8);
        Task Invite(string? header = null, string? proof = null) => Send(Request("INVITE", uri, branch, sequence, to,
            [("Contact", Contact()), ("Allow", "INVITE, ACK, CANCEL, BYE, OPTIONS"), ("Content-Type", "application/sdp"), .. header is null ? Array.Empty<(string, string)>() : [(header, proof!)]], offer));

        using var closing = new CancellationTokenSource();
        Task<SipMessage?> Next() => SipMessage.ReadAsync(stream, closing.Token);
        await Invite().ConfigureAwait(false);
        var next = Next();
        var given = Task.Delay(RingFor, CancellationToken.None);
        using var userStops = new CancellationTokenSource();
        var stopped = Task.Delay(Timeout.Infinite, cancel);
        bool provisional = false, giving = false, takenBack = false, proven = false, rang = false;
        async Task TakeBackAsync()
        {
            takenBack = true;
            await Send(Request("CANCEL", uri, branch, sequence, to)).ConfigureAwait(false);
            given = Task.Delay(TimeSpan.FromSeconds(4), CancellationToken.None);
        }
        SipMessage? answer = null;
        try
        {
            while (answer is null)
            {
                var first = giving ? await Task.WhenAny(next, given).ConfigureAwait(false) : await Task.WhenAny(next, given, stopped).ConfigureAwait(false);
                if (first != next)
                {
                    if (giving) return cancel.IsCancellationRequested ? CallResult.Cancelled : rang ? CallResult.NoAnswer : CallResult.Unreachable;
                    // Taken back; what comes of it is waited for a moment longer.
                    giving = true;
                    // Not before the first sign of the service (RFC 3261, 9.1); without waiting for it the phone would ring on with nobody there.
                    if (provisional) await TakeBackAsync().ConfigureAwait(false); else given = Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None);
                    continue;
                }
                var message = await next.ConfigureAwait(false) ?? throw new IOException();
                next = Next();
                if (message.Status == 0) { await AnswerAsync(message).ConfigureAwait(false); continue; }
                if (message["Call-ID"] != callId || message.Sequence != (sequence, "INVITE")) continue;
                if (message.Status < 200)
                {
                    provisional = true;
                    if (giving && !takenBack) { await TakeBackAsync().ConfigureAwait(false); continue; }
                    if (message.Status is 180 or 183 && !rang) { rang = true; OnRinging?.Invoke(); }
                    continue;
                }
                if (message.Status < 300) { answer = message; break; }
                await Send(Request("ACK", uri, branch, sequence, message["To"] ?? to)).ConfigureAwait(false);
                Detail = message.First[8..];
                if (message.Status is 401 or 407 && !proven && !giving)
                {
                    var (asks, answers) = message.Status == 401 ? ("WWW-Authenticate", "Authorization") : ("Proxy-Authenticate", "Proxy-Authorization");
                    if (SipDigest.Answer(message.All(asks), account, password, "INVITE", uri) is not { } proof) return CallResult.Refused;
                    proven = true;
                    sequence++;
                    branch = "z9hG4bK" + Token(8);
                    provisional = false;
                    await Invite(answers, proof).ConfigureAwait(false);
                    continue;
                }
                if (cancel.IsCancellationRequested) return CallResult.Cancelled;
                return message.Status switch
                {
                    401 or 403 or 407 => CallResult.WrongAccount,
                    404 or 604 => CallResult.NoSuchPhone,
                    408 or 487 => CallResult.NoAnswer,
                    480 => rang ? CallResult.NoAnswer : CallResult.PhoneOffline,
                    486 or 600 or 603 => CallResult.Declined,
                    _ => CallResult.Refused,
                };
            }

            // Answered: from here on it is a dialog, which has to be ended properly whatever happens.
            var dialogTo = answer["To"] ?? to;
            var target = answer["Contact"] is { } contact ? SipMessage.Address(SipMessage.Split(contact).First()) : uri;
            var route = answer.All("Record-Route").SelectMany(SipMessage.Split).Reverse().Select(r => ("Route", r)).ToList();
            int inviteNumber = sequence;
            Task Acknowledge() => Send(Request("ACK", target, "z9hG4bK" + Token(8), inviteNumber, dialogTo, route));
            await Acknowledge().ConfigureAwait(false);
            bool hungUp = false;
            try
            {
                if (giving) return cancel.IsCancellationRequested ? CallResult.Cancelled : CallResult.NoAnswer;
                if (CallSound.Read(answer.Body) is not { } phone) { Detail = "no common sound"; return CallResult.Silent; }
                answered = true;
                OnAnswered?.Invoke();
                using var end = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                var speaking = sound.RunAsync(phone, line, end.Token);
                var silence = Task.Delay(StayOpen, end.Token);
                while (!speaking.IsCompleted)
                {
                    var first = await Task.WhenAny(speaking, next, silence).ConfigureAwait(false);
                    if (first == speaking) break;
                    if (first == silence)
                    {
                        if (end.IsCancellationRequested) break;
                        await WriteAsync("\r\n\r\n"u8.ToArray()).ConfigureAwait(false); // Or the router forgets the connection.
                        silence = Task.Delay(StayOpen, end.Token);
                        continue;
                    }
                    if (await next.ConfigureAwait(false) is not { } message) { end.Cancel(); break; }
                    next = Next();
                    if (message.Status == 0)
                    {
                        if (message["Call-ID"] == callId && message.Method is "INVITE" or "UPDATE" && message.Body.Length > 0 && CallSound.Read(message.Body) is { } changed)
                        {
                            sound.Change(changed);
                            if (message["Contact"] is { } moved) target = SipMessage.Address(SipMessage.Split(moved).First());
                            await AnswerAsync(message, sound.Offer(changed.Direction switch { "sendonly" => "recvonly", "recvonly" => "sendonly", var same => same })).ConfigureAwait(false);
                            continue;
                        }
                        if (message.Method == "INFO" && message["Call-ID"] == callId && !sound.KeysAsSound && PressedKey(message.Body) is { } key) line.Press(key);
                        await AnswerAsync(message).ConfigureAwait(false);
                        if (message.Method == "BYE" && message["Call-ID"] == callId) { hungUp = true; end.Cancel(); break; }
                    }
                    else if (message.Status is >= 200 and < 300 && message.Sequence == (inviteNumber, "INVITE")) await Acknowledge().ConfigureAwait(false); // Ours got lost.
                }
                await speaking.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                HeardPhone = sound.Heard > 0;
                Detail = $"sound from the phone: {sound.Heard}";
                return CallResult.Answered;
            }
            finally
            {
                if (!hungUp)
                {
                    await Send(Request("BYE", target, "z9hG4bK" + Token(8), ++sequence, dialogTo, route)).ConfigureAwait(false);
                    // Closed only once it has arrived.
                    await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            closing.Cancel();
            await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        Task AnswerAsync(SipMessage request, string? sound = null)
        {
            if (request.Method == "ACK") return Task.CompletedTask;
            var status = sound is not null || request.Method is "BYE" or "OPTIONS" or "INFO" or "UPDATE" or "NOTIFY" or "MESSAGE" && request["Call-ID"] == callId ? "200 OK"
                : request.Method == "INVITE" ? "488 Not Acceptable Here" : "481 Call/Transaction Does Not Exist";
            var headers = request.All("Via").Select(v => ("Via", v)).ToList();
            foreach (var name in new[] { "From", "To", "Call-ID", "CSeq" }) if (request[name] is { } value) headers.Add((name, value));
            if (sound is not null) headers.AddRange([("Contact", Contact()), ("Content-Type", "application/sdp")]);
            return Send(new() { First = "SIP/2.0 " + status, Headers = headers, Body = sound ?? "" });
        }
    }
}
