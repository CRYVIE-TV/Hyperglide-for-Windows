using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
namespace Hyperglide.Phone;

public enum TailscaleState { Missing, NotRunning, SignedOut, NoCertificates, Ready }
public enum ServeResult { Serving, Taken, Public, Failed }

/// <summary>The Tailscale program on this PC: who is signed in, and passing the private address on to Hyperglide. It never opens anything
/// to the internet (Funnel), and refuses to work where someone else did.</summary>
public sealed class Tailscale(Func<string[], CancellationToken, Task<Tailscale.Result?>>? run = null)
{
    public sealed record Result(int Code, string Output, string Error);
    public sealed record Info(TailscaleState State, string Host = "", string Owner = "");
    private readonly Func<string[], CancellationToken, Task<Result?>> run = run ?? RunAsync;

    public async Task<Info> StatusAsync(CancellationToken cancel = default)
    {
        if (await run(["status", "--json"], cancel) is not { } r) return new(TailscaleState.Missing);
        try
        {
            using var json = JsonDocument.Parse(r.Output);
            var root = json.RootElement;
            var state = root.GetProperty("BackendState").GetString();
            if (state is "NeedsLogin" or "NeedsMachineAuth") return new(TailscaleState.SignedOut);
            if (state != "Running") return new(TailscaleState.NotRunning);
            var self = root.GetProperty("Self");
            var host = (self.GetProperty("DNSName").GetString() ?? "").TrimEnd('.').ToLowerInvariant();
            var owner = root.GetProperty("User").TryGetProperty(self.GetProperty("UserID").GetRawText(), out var user) ? user.GetProperty("LoginName").GetString() ?? "" : "";
            bool certified = root.TryGetProperty("CertDomains", out var domains) && domains.ValueKind == JsonValueKind.Array
                && domains.EnumerateArray().Any(d => string.Equals(d.GetString(), host, StringComparison.OrdinalIgnoreCase));
            return host.Length == 0 || owner.Length == 0 ? new(TailscaleState.NotRunning) : new(certified ? TailscaleState.Ready : TailscaleState.NoCertificates, host, owner);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return new(TailscaleState.NotRunning); }
    }

    public async Task<ServeResult> ServeAsync(string host, int port, CancellationToken cancel = default)
    {
        var now = await ServingAsync(host, port, cancel);
        if (now is not null) return now.Value;
        await run(["serve", "--bg", "--yes", "--https=443", Target(port)], cancel);
        return await ServingAsync(host, port, cancel) ?? ServeResult.Failed;
    }

    /// <summary>Takes back only what ServeAsync set up. False: Tailscale didn't answer, so it may still be there.</summary>
    public async Task<bool> StopServingAsync(string host, int port, CancellationToken cancel = default)
    {
        var now = await ServingAsync(host, port, cancel);
        if (now == ServeResult.Serving)
        {
            await run(["serve", "--https=443", "off"], cancel);
            now = await ServingAsync(host, port, cancel);
        }
        return now is not (ServeResult.Serving or ServeResult.Failed);
    }

    /// <summary>What the address leads to now; null: nowhere.</summary>
    private async Task<ServeResult?> ServingAsync(string host, int port, CancellationToken cancel)
    {
        if (await run(["serve", "status", "--json"], cancel) is not { Code: 0 } r) return ServeResult.Failed;
        try
        {
            using var json = JsonDocument.Parse(r.Output);
            var root = json.RootElement;
            if (root.TryGetProperty("AllowFunnel", out var funnel) && funnel.ValueKind == JsonValueKind.Object
                && funnel.EnumerateObject().Any(f => f.Name.EndsWith(":443") && f.Value.ValueKind == JsonValueKind.True)) return ServeResult.Public;
            if (!root.TryGetProperty("TCP", out var tcp) || tcp.ValueKind != JsonValueKind.Object || !tcp.TryGetProperty("443", out _)) return null;
            return root.TryGetProperty("Web", out var web) && web.TryGetProperty(host + ":443", out var site) && site.TryGetProperty("Handlers", out var handlers)
                && handlers.EnumerateObject().ToList() is [{ Name: "/" } only] && only.Value.TryGetProperty("Proxy", out var proxy) && proxy.GetString() == Target(port)
                ? ServeResult.Serving : ServeResult.Taken;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ServeResult.Failed; }
    }
    private static string Target(int port) => $"http://127.0.0.1:{port}";

    private static async Task<Result?> RunAsync(string[] args, CancellationToken cancel)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        if (!File.Exists(exe)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var p = new Process { StartInfo = ProgramStart.Lowered(new(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true }) };
        try
        {
            p.Start();
            p.StandardInput.Close(); // Nothing to answer a question with.
            var output = p.StandardOutput.ReadToEndAsync(limit.Token);
            var error = p.StandardError.ReadToEndAsync(limit.Token);
            await p.WaitForExitAsync(limit.Token);
            return new(p.ExitCode, await output, await error);
        }
        catch (Win32Exception) { return null; }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            cancel.ThrowIfCancellationRequested();
            return new(-1, "", "timeout");
        }
    }
}
