using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
namespace Hyperglide.Phone;

/// <summary>Keeps Jarvis' account signed in to Linphone's service, so that it can be rung, and answers the calls of one account: the user's own.
/// The one encrypted connection goes out from this PC, so nothing has to be opened in the firewall. Everything is called on any thread.</summary>
/// <param name="caller">The only account whose calls are taken. The service lets nobody use its names without their password.</param>
internal sealed class SipListener(string account, string password, string caller)
{
    private const string Service = "sip:" + SipCall.Domain;
    private static readonly TimeSpan Reply = TimeSpan.FromSeconds(10), StayOpen = TimeSpan.FromSeconds(25);

    public Func<CancellationToken, Task<(Stream Stream, IPEndPoint Local)>> Connect { get; init; } = SipCall.ConnectAsync;
    public string? StunServer { get; init; } = "stun.linphone.org";
    public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>After the service turned an account down that it had taken before.</summary>
    public TimeSpan RefusedRetry { get; init; } = TimeSpan.FromMinutes(5);
    private const int MostRefusals = 6;
    /// <summary>The state, and what the service said; never the password.</summary>
    public Action<CallReception, string>? OnState { get; init; }
    /// <summary>The user rings. Gives the line to talk on and what hangs up, or no line and the status to refuse with.
    /// The token: they have given up, or the connection is gone.</summary>
    public required Func<CancellationToken, Task<(CallLine? Line, CancellationToken HangUp, string Refusal)>> OnCall { get; init; }
    public Action<CallLine>? OnAnswered { get; init; }
    /// <summary>After every line that was given. With whether it was answered, and how many sound packets came.</summary>
    public Action<bool, int>? OnEnded { get; init; }
    /// <summary>The phone offered no sound this side can encrypt: it was told "busy" and is to be rung back, for then this side makes the offer.</summary>
    public Action? OnRingBack { get; init; }
    public Action<string>? Log { get; init; }

    private static string Token(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
    /// <summary>The same on every start, so that the service replaces the sign-in from before.</summary>
    private readonly string instance = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"Hyperglide {Environment.MachineName} {account}")).AsSpan(0, 16)).ToString();
    private bool isIn;

    /// <summary>Until cancelled, or until the service turns the account down.</summary>
    public async Task RunAsync(CancellationToken cancel)
    {
        var retry = FirstRetry;
        bool everIn = false;
        int refusals = 0;
        try
        {
            while (true)
            {
                isIn = false;
                OnState?.Invoke(CallReception.Connecting, "");
                string why;
                try
                {
                    using var starting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    starting.CancelAfter(TimeSpan.FromSeconds(12));
                    var (stream, local) = await Connect(starting.Token).ConfigureAwait(false);
                    await using (stream.ConfigureAwait(false))
                        if (await new Connection(this, stream, local).ServeAsync(cancel).ConfigureAwait(false) is { } refused)
                        {
                            everIn |= isIn;
                            // An account that worked until now: the service may be in trouble for a moment.
                            if (!everIn || (refusals = isIn ? 1 : refusals + 1) >= MostRefusals) { OnState?.Invoke(CallReception.WrongAccount, refused); return; }
                            OnState?.Invoke(CallReception.Unreachable, refused);
                            await Task.Delay(RefusedRetry, cancel).ConfigureAwait(false);
                            continue;
                        }
                    why = "closed";
                }
                catch (Exception e) when (!cancel.IsCancellationRequested && e is IOException or SocketException or System.Security.Authentication.AuthenticationException or OperationCanceledException or InvalidDataException or ObjectDisposedException)
                { why = e.GetType().Name; }
                cancel.ThrowIfCancellationRequested();
                if (isIn) (retry, everIn, refusals) = (FirstRetry, true, 0);
                OnState?.Invoke(CallReception.Unreachable, why);
                await Task.Delay(retry, cancel).ConfigureAwait(false);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
        }
        catch (Exception) when (cancel.IsCancellationRequested) { }
    }

    /// <summary>One call that came in.</summary>
    private sealed class Incoming(SipMessage invite, CancellationToken stop) : IDisposable
    {
        private int settled;
        public readonly SipMessage Invite = invite;
        /// <summary>Where the phone is now: it may change networks in the middle of a call.</summary>
        public string Contact = invite["Contact"] ?? invite["From"]!;
        public readonly string Tag = Token(5);
        public readonly CancellationTokenSource End = CancellationTokenSource.CreateLinkedTokenSource(stop);
        public CallSound? Sound;
        public CallLine? Line;
        public SipMessage? Accepted;
        public volatile bool HungUp, Acknowledged;
        public DateTimeOffset AgainAt;
        public int Again;
        public Task Running = Task.CompletedTask;
        /// <summary>A call gets one last answer: taken, refused or taken back.</summary>
        public bool Settle() => Interlocked.Exchange(ref settled, 1) == 0;
        public void Dispose() { Sound?.Dispose(); End.Dispose(); }
    }

    private sealed class Connection(SipListener host, Stream stream, IPEndPoint local)
    {
        private readonly SemaphoreSlim writing = new(1, 1);
        private readonly string callId = Token(12), fromTag = Token(5);
        private int sequence;
        private bool proven, provenAgain;
        private Incoming? call;
        private string Me => $"sip:{host.Account}@{SipCall.Domain}";
        private string Contact => $"<sip:{host.Account}@{local};transport=tls>";

        private async Task WriteAsync(byte[] bytes)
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
        private (string, string) Via() => ("Via", $"SIP/2.0/TLS {local};branch=z9hG4bK{Token(8)};rport;alias");

        private Task RegisterAsync(string? header = null, string? proof = null) => WriteAsync(new SipMessage
        {
            First = $"REGISTER {Service} SIP/2.0",
            Headers = [Via(), ("Max-Forwards", "70"), ("From", $"<{Me}>;tag={fromTag}"), ("To", $"<{Me}>"), ("Call-ID", callId), ("CSeq", $"{++sequence} REGISTER"),
                ("Contact", $"{Contact};+sip.instance=\"<urn:uuid:{host.instance}>\""), ("Expires", "600"), ("Allow", "INVITE, ACK, CANCEL, BYE, OPTIONS, INFO"), ("User-Agent", "Hyperglide"),
                .. header is null ? Array.Empty<(string, string)>() : [(header, proof!)]],
        }.Encode());

        private Task AnswerAsync(SipMessage request, string status, string? tag = null, string body = "")
        {
            var headers = request.All("Via").Select(v => ("Via", v)).Concat(request.All("Record-Route").Select(r => ("Record-Route", r))).ToList();
            foreach (var name in new[] { "From", "Call-ID", "CSeq" }) if (request[name] is { } value) headers.Add((name, value));
            if (request["To"] is { } to) headers.Add(("To", tag is null || SipMessage.Tag(to) is not null ? to : $"{to};tag={tag}"));
            if (body.Length > 0) headers.AddRange([("Contact", Contact), ("Allow", "INVITE, ACK, CANCEL, BYE, OPTIONS, INFO"), ("Content-Type", "application/sdp")]);
            var answer = new SipMessage { First = "SIP/2.0 " + status, Headers = headers, Body = body };
            if (call is { } c && request == c.Invite && body.Length > 0) c.Accepted = answer;
            return WriteAsync(answer.Encode());
        }

        /// <returns>What the service said when it turned the account down; null when the connection has closed.</returns>
        public async Task<string?> ServeAsync(CancellationToken cancel)
        {
            using var closing = new CancellationTokenSource();
            var next = SipMessage.ReadAsync(stream, closing.Token);
            var stopped = Task.Delay(Timeout.Infinite, cancel);
            try
            {
                await RegisterAsync().ConfigureAwait(false);
                DateTimeOffset? replyBy = DateTimeOffset.UtcNow + Reply;
                var renewAt = DateTimeOffset.MaxValue;
                var aliveAt = DateTimeOffset.UtcNow + StayOpen;
                while (true)
                {
                    if (call is { Running.IsCompleted: true } over) { over.Dispose(); call = null; }
                    var again = call is { Accepted: not null, Acknowledged: false } waiting ? waiting.AgainAt : DateTimeOffset.MaxValue;
                    var due = new[] { replyBy ?? DateTimeOffset.MaxValue, renewAt, aliveAt, again }.Min() - DateTimeOffset.UtcNow;
                    using var tick = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    var first = await Task.WhenAny(next, stopped, Task.Delay(due > TimeSpan.Zero ? due : TimeSpan.Zero, tick.Token)).ConfigureAwait(false);
                    tick.Cancel();
                    if (cancel.IsCancellationRequested) return null;
                    if (first != next)
                    {
                        var now = DateTimeOffset.UtcNow;
                        if (now >= replyBy) throw new IOException();
                        if (now >= renewAt) { proven = provenAgain = false; (renewAt, replyBy) = (DateTimeOffset.MaxValue, now + Reply); await RegisterAsync().ConfigureAwait(false); }
                        if (now >= aliveAt) { aliveAt = now + StayOpen; await WriteAsync("\r\n\r\n"u8.ToArray()).ConfigureAwait(false); }
                        if (now >= again && call is { Accepted: { } accepted } c)
                        {
                            if (++c.Again > 15) c.End.Cancel(); // Nobody took the answer.
                            else await WriteAsync(accepted.Encode()).ConfigureAwait(false);
                            c.AgainAt = now + TimeSpan.FromSeconds(2);
                        }
                        continue;
                    }
                    if (await next.ConfigureAwait(false) is not { } message) return null;
                    next = SipMessage.ReadAsync(stream, closing.Token);
                    if (message.Status == 0) { await RequestAsync(message, cancel).ConfigureAwait(false); continue; }
                    if (message["Call-ID"] != callId || message.Sequence != (sequence, "REGISTER") || message.Status < 200) continue;
                    if (message.Status < 300)
                    {
                        replyBy = null;
                        renewAt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(Granted(message) * 0.8);
                        if (!host.isIn) { host.isIn = true; host.OnState?.Invoke(CallReception.Ready, ""); }
                    }
                    // Stale: the proof was right, only its one-time number too old.
                    else if (message.Status is 401 or 407 && (!proven || !provenAgain && IsStale(message)))
                    {
                        (provenAgain, proven) = (proven, true);
                        var (asks, answers) = message.Status == 401 ? ("WWW-Authenticate", "Authorization") : ("Proxy-Authenticate", "Proxy-Authorization");
                        if (SipDigest.Answer(message.All(asks), host.Account, host.Password, "REGISTER", Service) is not { } proof) return message.First[8..];
                        await RegisterAsync(answers, proof).ConfigureAwait(false);
                    }
                    else if (message.Status is 401 or 403 or 404 or 407) return message.First[8..];
                    else throw new IOException(); // Tried again later.
                }
            }
            finally
            {
                closing.Cancel();
                await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (call is { } c)
                {
                    c.End.Cancel();
                    await c.Running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    c.Dispose();
                }
            }
        }

        private static bool IsStale(SipMessage m) => m.All("WWW-Authenticate").Concat(m.All("Proxy-Authenticate")).Any(c => c.Replace("\"", "").Replace(" ", "").Contains("stale=true", StringComparison.OrdinalIgnoreCase));

        /// <summary>For how many seconds the service keeps this sign-in.</summary>
        private int Granted(SipMessage message)
        {
            var mine = message.All("Contact").SelectMany(SipMessage.Split).FirstOrDefault(c => c.Contains(local.ToString(), StringComparison.Ordinal) || c.Contains(host.instance, StringComparison.OrdinalIgnoreCase));
            var said = mine?.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))?[8..] ?? message["Expires"];
            return Math.Clamp(int.TryParse(said, out int seconds) ? seconds : 600, 30, 3600);
        }

        /// <summary>The whole address, with the service's name: only for that one does the service ask for the password.</summary>
        private bool IsUser(SipMessage m) => m.All("From").Take(2).ToArray() is [var from]
            && SipMessage.Address(from).Split(';', '?')[0].Trim().Equals($"sip:{host.Caller}@{SipCall.Domain}", StringComparison.OrdinalIgnoreCase);

        private async Task RequestAsync(SipMessage m, CancellationToken cancel)
        {
            var mine = call is { } c && c.Invite["Call-ID"] == m["Call-ID"] ? c : null;
            switch (m.Method)
            {
                case "ACK": if (mine is not null) mine.Acknowledged = true; return;
                case "OPTIONS": await AnswerAsync(m, "200 OK", Token(5)).ConfigureAwait(false); return;
                case "INVITE" when mine is not null:
                    if (SipMessage.Tag(m["To"]) is null) return; // The same once more.
                    if (mine.Sound is { } sound && CallSound.Read(m.Body) is { } changed)
                    {
                        sound.Change(changed);
                        if (m["Contact"] is { } moved) mine.Contact = moved;
                        await AnswerAsync(m, "200 OK", null, sound.Answer(m.Body, changed)).ConfigureAwait(false);
                    }
                    else await AnswerAsync(m, "488 Not Acceptable Here").ConfigureAwait(false);
                    return;
                case "INVITE" when SipMessage.Tag(m["To"]) is not null: await AnswerAsync(m, "481 Call/Transaction Does Not Exist").ConfigureAwait(false); return; // Of a call that is over.
                case "INVITE":
                    if (!IsUser(m))
                    {
                        host.Log?.Invoke("call in: refused, not the user's account");
                        await AnswerAsync(m, "603 Decline", Token(5)).ConfigureAwait(false);
                    }
                    else if (call is { Running.IsCompleted: false }) await AnswerAsync(m, "486 Busy Here", Token(5)).ConfigureAwait(false);
                    else
                    {
                        call?.Dispose();
                        call = new(m, cancel);
                        await AnswerAsync(m, "100 Trying").ConfigureAwait(false);
                        var taken = call;
                        taken.Running = Task.Run(() => TakeAsync(taken), CancellationToken.None);
                    }
                    return;
                case "CANCEL":
                    await AnswerAsync(m, mine is null ? "481 Call/Transaction Does Not Exist" : "200 OK", mine?.Tag).ConfigureAwait(false);
                    if (mine is not null && mine.Settle()) { mine.End.Cancel(); await AnswerAsync(mine.Invite, "487 Request Terminated", mine.Tag).ConfigureAwait(false); }
                    return;
                case "BYE":
                    if (mine is not null) { mine.HungUp = true; mine.End.Cancel(); }
                    await AnswerAsync(m, mine is null ? "481 Call/Transaction Does Not Exist" : "200 OK").ConfigureAwait(false);
                    return;
                case "INFO" when mine is not null:
                    if (mine.Sound is { KeysAsSound: false } && SipCall.PressedKey(m.Body) is { } key) mine.Line?.Press(key);
                    await AnswerAsync(m, "200 OK").ConfigureAwait(false);
                    return;
                default: await AnswerAsync(m, m.Method is "NOTIFY" or "MESSAGE" ? "200 OK" : "405 Method Not Allowed", Token(5)).ConfigureAwait(false); return;
            }
        }

        private async Task TakeAsync(Incoming c)
        {
            var end = c.End.Token;
            CancellationTokenRegistration hangUp = default;
            bool answered = false;
            try
            {
                if (CallSound.Read(c.Invite.Body) is not { } phone)
                {
                    if (!c.Settle()) return;
                    await AnswerAsync(c.Invite, "486 Busy Here", c.Tag).ConfigureAwait(false);
                    host.OnRingBack?.Invoke();
                    return;
                }
                await AnswerAsync(c.Invite, "180 Ringing", c.Tag).ConfigureAwait(false);
                var (line, stop, refusal) = await host.OnCall(end).ConfigureAwait(false);
                if (line is null) { if (c.Settle()) await AnswerAsync(c.Invite, refusal, c.Tag).ConfigureAwait(false); return; }
                c.Line = line;
                hangUp = stop.Register(c.End.Cancel);
                var sound = c.Sound = new CallSound(local.Address);
                if (host.StunServer is { } server) await sound.FindAddressAsync(server, 3478, end).ConfigureAwait(false);
                if (!c.Settle()) return;
                c.AgainAt = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
                answered = true;
                await AnswerAsync(c.Invite, "200 OK", c.Tag, sound.Answer(c.Invite.Body, phone)).ConfigureAwait(false);
                host.OnAnswered?.Invoke(line);
                await sound.RunAsync(phone, line, end).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException) { }
            finally
            {
                hangUp.Dispose();
                c.Line?.End();
                try
                {
                    if (answered && !c.HungUp) await ByeAsync(c).ConfigureAwait(false);
                    else if (!answered && c.Settle()) await AnswerAsync(c.Invite, "480 Temporarily Unavailable", c.Tag).ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
                if (c.Line is not null) host.OnEnded?.Invoke(answered, c.Sound?.Heard ?? 0);
            }
        }

        /// <summary>The way back is the way the call came.</summary>
        private Task ByeAsync(Incoming c)
        {
            var target = SipMessage.Address(SipMessage.Split(c.Contact).First());
            return WriteAsync(new SipMessage
            {
                First = $"BYE {target} SIP/2.0",
                Headers = [Via(), ("Max-Forwards", "70"), ("From", $"{c.Invite["To"]};tag={c.Tag}"), ("To", c.Invite["From"]!), ("Call-ID", c.Invite["Call-ID"]!), ("CSeq", "1 BYE"), ("User-Agent", "Hyperglide"),
                    .. c.Invite.All("Record-Route").SelectMany(SipMessage.Split).Select(r => ("Route", r))],
            }.Encode());
        }
    }
    private string Account => account;
    private string Password => password;
    private string Caller => caller;
}
