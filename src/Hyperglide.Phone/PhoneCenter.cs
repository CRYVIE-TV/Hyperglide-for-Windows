using System.Net.Sockets;
using System.Text.Json;
using QRCoder;
namespace Hyperglide.Phone;

/// <summary>Access from the phone, on or off. Brings up the page once Tailscale is ready and looks again while it isn't. UI thread; what
/// happens elsewhere is brought to it.</summary>
public sealed class PhoneCenter : IPhoneCenter, IDisposable
{
    public const int Port = 47831;
    private static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(20), ClearAgain = TimeSpan.FromMinutes(1);
    private readonly AppSettings settings;
    private readonly PhoneAccess access;
    private readonly Tailscale tailscale;
    private readonly int port;
    private readonly SynchronizationContext ui;
    private readonly SemaphoreSlim changing = new(1, 1);
    private readonly Timer again;
    private PhoneServer? server;
    private PhoneLine? line;
    private string host = "", owner = "";
    private PhonePhase phase = PhonePhase.Off;
    private bool disposed;
    private readonly ISecretStore secrets;
    private const string PushName = "phone-push";
    private sealed record Pushing(string Key, PushTarget? Target);
    private Pushing? pushing;
    private WebPush? push;

    public PhoneCenter(AppSettings settings, ISecretStore secrets, Tailscale? tailscale = null, int port = Port)
    {
        const string name = "phone-pairing";
        (this.settings, this.secrets, this.tailscale, this.port) = (settings, secrets, tailscale ?? new(), port);
        ui = SynchronizationContext.Current ?? new();
        access = new(() => secrets.Read(name), text => secrets.Write(name, text), () => secrets.Delete(name));
        access.Changed += () => ui.Post(_ => { ForgetPush(); line?.End("pin"); Changed?.Invoke(); }, null);
        again = new(_ => ui.Post(_ => { if (!disposed && HasWork) _ = CheckAsync(); }, null));
    }

    public PhoneStatus Status => new(phase, host, access.IsPaired, line is { IsEnded: false });
    public event Action? Changed;
    /// <summary>The phone's page opened its line; the one before has been hung up.</summary>
    public event Action<PhoneLine>? Connected;

    /// <summary>Also when it is off: an address that couldn't be taken back would lead whoever takes the port later to the phone.</summary>
    private bool HasWork => settings.PhoneAccess || settings.PhoneServedAt.Length > 0;
    public void Launch() { if (HasWork) _ = CheckAsync(); }

    public Task SetOnAsync(bool on)
    {
        settings.PhoneAccess = on;
        return CheckAsync();
    }

    /// <summary>Brings everything in line with the setting and with what Tailscale says now.</summary>
    public async Task CheckAsync()
    {
        line?.EndIfOver();
        await changing.WaitAsync();
        try
        {
            if (disposed) return;
            if (!settings.PhoneAccess)
            {
                access.DropCode();
                bool served = server is not null || phase != PhonePhase.Off;
                await CloseAsync();
                if (served && host.Length > 0) settings.PhoneServedAt = host;
                await StopServingAsync();
                Set(PhonePhase.Off);
                return;
            }
            if (server is null) Set(PhonePhase.Checking);
            var info = await tailscale.StatusAsync();
            if (disposed) return;
            if (info.State != TailscaleState.Ready || info.Host != host || info.Owner != owner) await CloseAsync();
            (host, owner) = (info.Host, info.Owner);
            Set(info.State switch
            {
                TailscaleState.Missing => PhonePhase.NoTailscale, TailscaleState.NotRunning => PhonePhase.TailscaleOff, TailscaleState.SignedOut => PhonePhase.SignedOut,
                TailscaleState.NoCertificates => PhonePhase.NoCertificates, _ => await OpenAsync(),
            });
        }
        finally
        {
            changing.Release();
            if (!disposed) again.Change(settings.PhoneAccess ? LookAgain : HasWork ? ClearAgain : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Tried again later when Tailscale isn't running now.</summary>
    private async Task StopServingAsync()
    {
        if (settings.PhoneServedAt is { Length: > 0 } at && await tailscale.StopServingAsync(at, port)) settings.PhoneServedAt = "";
    }

    private async Task<PhonePhase> OpenAsync()
    {
        settings.PhoneServedAt = host; // First: whatever happens now, it is taken back.
        if (server is null)
        {
            var next = new PhoneServer(access, host, owner, port, l => ui.Post(_ => Take(l), null));
            try { await next.StartAsync(); }
            catch (Exception e) when (e is IOException or SocketException) { await next.DisposeAsync(); await StopServingAsync(); return PhonePhase.PortTaken; } // Whoever has it must not get the phone's page.
            server = next;
        }
        var served = await tailscale.ServeAsync(host, port);
        if (served == ServeResult.Serving) return PhonePhase.Ready;
        await CloseAsync(); // Above all when the address is open to the internet.
        return served switch { ServeResult.Taken => PhonePhase.AddressTaken, ServeResult.Public => PhonePhase.Public, _ => PhonePhase.Failed };
    }

    private void Take(PhoneLine next)
    {
        if (disposed || server is null) { next.End(); return; }
        line?.End("elsewhere");
        line = next;
        next.Ended += () => ui.Post(_ => { if (line == next) { line = null; Changed?.Invoke(); } }, null);
        if (next.IsEnded) line = null;
        else Connected?.Invoke(next);
        Changed?.Invoke();
    }

    public PhoneInvite? Invite()
    {
        if (phase != PhonePhase.Ready) return null;
        var (code, until) = access.NewCode();
        using var data = QRCodeGenerator.GenerateQrCode($"https://{host}/#{code}", QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        return new(code[..4] + "-" + code[4..], "https://" + host, until, png.GetGraphic(8));
    }
    public void Unpair() => access.Unpair();

    // ---- Notifications

    private Pushing Push
    {
        get
        {
            if (pushing is not null) return pushing;
            try { pushing = secrets.Read(PushName) is { } saved ? JsonSerializer.Deserialize<Pushing>(saved) : null; }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            return pushing ??= new(WebPush.NewKey(), null);
        }
    }
    private WebPush Sender => push ??= new(Push.Key);
    public string PushKey => Sender.PublicKey;
    public bool CanNotify => Push.Target is not null;

    internal void SavePush(JsonElement subscription)
    {
        string Text(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
        if (!subscription.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Object) return;
        var target = new PushTarget(Text(subscription, "endpoint"), Text(keys, "p256dh"), Text(keys, "auth"));
        if (target.IsValid) KeepPush(target);
    }
    private void KeepPush(PushTarget? target)
    {
        pushing = Push with { Target = target };
        try { secrets.Write(PushName, JsonSerializer.Serialize(pushing)); } catch (InvalidOperationException) { }
        Changed?.Invoke();
    }
    private void ForgetPush() { if (CanNotify) KeepPush(null); }

    public async Task<bool> NotifyAsync(string title, string body)
    {
        if (Push.Target is not { } target || host.Length == 0) return false;
        var sent = await Sender.SendAsync(target, title, body, "https://" + host + "/");
        if (sent is null && Push.Target == target) KeepPush(null);
        return sent == true;
    }
    public Task<bool> TestNotificationAsync() => NotifyAsync(L10n.Tr("phone.alert.test.title"), L10n.Tr("phone.alert.open"));

    public void HangUp() => line?.End();

    private async Task CloseAsync()
    {
        line?.End();
        line = null;
        if (server is { } old) { server = null; await old.DisposeAsync(); }
    }

    private void Set(PhonePhase next)
    {
        if (phase == next) return;
        phase = next;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        push?.Dispose();
        again.Dispose();
        line?.End();
        if (server is { } old) { server = null; Task.Run(async () => await old.DisposeAsync()).Wait(TimeSpan.FromSeconds(3)); }
        // Or any program that takes the port later would answer the phone under Hyperglide's address. The next start brings it back.
        if (settings.PhoneServedAt is { Length: > 0 } at)
            try { if (Task.Run(() => tailscale.StopServingAsync(at, port)) is var stopping && stopping.Wait(TimeSpan.FromSeconds(3)) && stopping.Result) settings.PhoneServedAt = ""; } catch (AggregateException) { }
    }
}
