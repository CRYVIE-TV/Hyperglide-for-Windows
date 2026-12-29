using System.ComponentModel;
using System.Text.RegularExpressions;
using Hyperglide.Core;
using Windows.Win32.UI.Shell;
namespace Hyperglide.Platform;

/// <summary>Why `open` failed. Short enough to feed back to the model.</summary>
public sealed class LaunchException(string message) : Exception(message);

/// <summary>What `open` did.</summary>
/// <param name="NotInFront">The app that should be in front but wasn't yet when `open` stopped waiting (a slow start). Keys sent now would go to another
/// app. Its Pid is -1 when it has no window yet.</param>
/// <param name="Pid">The app that opened, whether or not it is in front.</param>
public sealed record OpenResult(string Message, (int Pid, string Name)? NotInFront = null, int? Pid = null);

public sealed record FrontBrowser(string Name, int Pid, string? ExePath);

internal interface IAppOpener
{
    void Prewarm();
    Task<OpenResult> OpenAsync(string target, Func<string, Task> approve, CancellationToken cancel);
    Task<OpenResult> OpenWebPageAsync(Uri url, FrontBrowser browser, CancellationToken cancel);
}

/// <summary>Opens URLs and starts or activates apps by name, id or path, then waits until the target is in front, so the next command goes to it.
/// Order: explicit URLs and existing paths; the exact name of a running, then of an installed app (before domains, so "zoom.us" can be an app);
/// an AUMID or package name; a bare domain, but never a file name; an app whose name contains the query. Apps, web pages, mail drafts, Windows settings pages
/// and folders open directly. Any other file or URL scheme can run code or connect somewhere, so `approve` is asked first, with the exact path or URL.</summary>
public sealed partial class AppLauncher : IAppOpener
{
    private const int MaxPromptTarget = 200;
    private static readonly HashSet<string> TrustedSchemes = ["http", "https", "mailto", "ms-settings"];
    private static readonly TimeSpan IndexLifetime = TimeSpan.FromSeconds(60);
    private static readonly char[] Quotes = [' ', '\t', '\r', '\n', '"', '\'', '`', '“', '”', '‘', '’', '„'];

    private readonly Func<List<InstalledApp>> readInstalled;
    private readonly Func<List<RunningApp>> readRunning;
    /// <summary>Tests replace it, so nothing opens. The last argument recognizes the app expected in front.</summary>
    private readonly Func<ProcessStartInfo?, RunningApp?, string?, Func<AppIdentity, bool>?, CancellationToken, Task<Landing>> start;
    private Task<List<InstalledApp>>? index;
    private long indexedAt;

    /// <param name="Name">The app that came up, null when none did.</param>
    internal sealed record Landing(bool InFront, int? Pid, string? Name);

    public AppLauncher() : this(AppIndex.Installed, AppIndex.Running, StartAsync) { }
    internal AppLauncher(Func<List<InstalledApp>> installed, Func<List<RunningApp>> running, Func<ProcessStartInfo?, RunningApp?, string?, Func<AppIdentity, bool>?, CancellationToken, Task<Landing>> start) =>
        (readInstalled, readRunning, this.start) = (installed, running, start);

    /// <summary>Reads the installed apps in the background, so the first `open` doesn't wait for it.</summary>
    public void Prewarm() => _ = InstalledAsync();

    private Task<List<InstalledApp>> InstalledAsync()
    {
        if (index is null || (index.IsCompleted && Stopwatch.GetElapsedTime(indexedAt) > IndexLifetime))
        {
            index = Task.Run(readInstalled);
            indexedAt = Stopwatch.GetTimestamp();
        }
        return index;
    }

    /// <summary>`approve` gets a question naming the file or URL and throws to cancel.</summary>
    public async Task<OpenResult> OpenAsync(string target, Func<string, Task> approve, CancellationToken cancel)
    {
        var query = target.Trim(Quotes);
        if (query.Length == 0) throw new LaunchException("open needs an app name or a URL");

        if (LocalPath(query) is { } path)
        {
            // Asked before the path is touched: looking at a network path already connects to its server.
            bool isShare = path.StartsWith(@"\\", StringComparison.Ordinal);
            if (isShare) await approve(Prompt(path));
            if (!File.Exists(path) && !Directory.Exists(path)) throw new LaunchException($"couldn't open {path.TruncatedForDisplay(80)}: there is no such file");
            if (!isShare && File.Exists(path) && !(await InstalledAsync()).Any(a => path.Equals(a.ExePath, StringComparison.OrdinalIgnoreCase))) await approve(Prompt(path));
            return await OpenDocumentAsync(path, path, cancel);
        }
        if (ExplicitUrl(query) is { } url)
        {
            if (!TrustedSchemes.Contains(url.Scheme)) await approve(Prompt(url.OriginalString));
            return await OpenDocumentAsync(url.AbsoluteUri, url.OriginalString, cancel);
        }

        var key = AppIndex.Normalize(query);
        var alias = AppIndex.Aliases.GetValueOrDefault(key);
        var running = readRunning();
        if ((ByKey(running, key) ?? ByKey(running, alias)) is { } open) return await LaunchAsync(open, null, [], cancel);
        var installed = await InstalledAsync();
        cancel.ThrowIfCancellationRequested();
        if ((installed.FirstOrDefault(a => a.Keys.Contains(key)) ?? installed.FirstOrDefault(a => alias is not null && a.Keys.Contains(alias))) is { } app) return await LaunchAsync(null, app, installed, cancel);
        if (query.Contains('!') || query.Contains('_'))
        {
            if (running.FirstOrDefault(r => Is(r.App.AppId) || Is(r.App.Aumid)) is { } byId) return await LaunchAsync(byId, null, installed, cancel);
            if (installed.FirstOrDefault(a => Is(a.Id) || a.Id.StartsWith(query + "!", StringComparison.OrdinalIgnoreCase)) is { } byAumid) return await LaunchAsync(null, byAumid, installed, cancel);
            bool Is(string? id) => query.Equals(id, StringComparison.OrdinalIgnoreCase);
        }
        if (BareDomain(query) is { } page) return await OpenDocumentAsync(page.AbsoluteUri, page.OriginalString, cancel);
        if (Fuzzy(key, running, installed) is { } match) return await LaunchAsync(match.Running, match.Installed, installed, cancel);

        var close = Suggestions(key, [.. running.Select(r => (r.App.Name, r.Keys)), .. installed.Select(a => (a.Name, a.Keys))]);
        throw new LaunchException(close.Count == 0 ? $"no app or website matches \"{query}\"" : $"no app matches \"{query}\"; did you mean {string.Join(", ", close.Select(n => $"\"{n}\""))}?");
    }

    private static string Prompt(string target) => L10n.Format("executor.prompt.open_target", target.TruncatedInTheMiddle(MaxPromptTarget));

    /// <summary>A web page in a new tab of this browser, for when the address bar of the current tab couldn't be used.</summary>
    public Task<OpenResult> OpenWebPageAsync(Uri url, FrontBrowser browser, CancellationToken cancel) => browser.ExePath is not { } exe ? OpenDocumentAsync(url.AbsoluteUri, url.OriginalString, cancel)
        : FinishAsync($"opened {url.OriginalString.TruncatedForDisplay(80)} in {browser.Name}", browser.Name, url.OriginalString,
            start(new(exe) { ArgumentList = { url.AbsoluteUri } }, null, null, a => exe.Equals(a.ExePath, StringComparison.OrdinalIgnoreCase), cancel));

    private async Task<OpenResult> LaunchAsync(RunningApp? running, InstalledApp? app, IReadOnlyList<InstalledApp> installed, CancellationToken cancel)
    {
        var name = running?.App.Name ?? app!.Name;
        var info = app is null ? null : new ProcessStartInfo(app.IsRegisteredPath ? app.Id : @"shell:AppsFolder\" + app.Id) { UseShellExecute = true };
        var others = installed.Where(i => i != app).Select(i => i.ExePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        Func<AppIdentity, bool>? isIt = app is null ? null : a => app.Id.Equals(a.Aumid, StringComparison.OrdinalIgnoreCase) || a.ExePath is not null && a.ExePath.Equals(app.ExePath, StringComparison.OrdinalIgnoreCase) || IsPartOf(app.ExePath, a.ExePath, others)
            || app.Keys.Contains(AppIndex.Normalize(a.Name)) || app.Keys.Contains(AppIndex.Normalize(a.ExeName));
        return await FinishAsync($"{(running is null ? "opened" : "switched to")} {name}", name, name, start(info, running, null, isIt, cancel));
    }

    /// <summary>Some programs start through a helper and show their window from another of their files: XyzStart.exe and XyzClient.exe in one folder. The folder
    /// alone doesn't say it, there may be other programs in it.</summary>
    /// <param name="others">What else is installed under a name of its own: XyzEditor.exe is no part of XyzViewer.exe.</param>
    internal static bool IsPartOf(string? started, string? shown, IReadOnlySet<string> others)
    {
        if (started is null || shown is null || others.Contains(shown) || !string.Equals(Path.GetDirectoryName(started), Path.GetDirectoryName(shown), StringComparison.OrdinalIgnoreCase)) return false;
        string a = Path.GetFileNameWithoutExtension(started).ToLowerInvariant(), b = Path.GetFileNameWithoutExtension(shown).ToLowerInvariant();
        int same = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        return same >= 5 && same * 2 >= Math.Max(a.Length, b.Length);
    }

    private Task<OpenResult> OpenDocumentAsync(string target, string shown, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var handler = Handler(target);
        return FinishAsync($"opened {shown.TruncatedForDisplay(80)}", "the app that opened it", shown, start(new(target) { UseShellExecute = true }, null, handler, handler is null ? null
            : a => handler.Equals(a.ExePath, StringComparison.OrdinalIgnoreCase), cancel), addApp: true);
    }

    private static async Task<OpenResult> FinishAsync(string message, string name, string target, Task<Landing> landing, bool addApp = false)
    {
        Landing l;
        try { l = await landing; }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or COMException) { throw new LaunchException($"couldn't open {target.TruncatedForDisplay(80)}: {e.Message.Trim().TrimEnd('.')}"); }
        if (addApp && l.Name is { } app) (message, name) = ($"{message} in {app}", app);
        return l.InFront ? new(message, null, l.Pid) : new(message + ", but it is not in front yet", (l.Pid ?? -1, name), l.Pid);
    }

    // ---- Matching

    private static RunningApp? ByKey(List<RunningApp> running, string? key) => key is null ? null : running.FirstOrDefault(r => r.Keys.Contains(key));

    /// <summary>First names that start with the query or have a word that does, then any that contain it; running apps first, then the shortest name:
    /// "chrome" finds "Google Chrome", not "Chrome Remote Desktop".</summary>
    private static (RunningApp? Running, InstalledApp? Installed)? Fuzzy(string key, List<RunningApp> running, List<InstalledApp> installed)
    {
        if (key.Length < 2) return null;
        (int, int, int, int)? Rank(string name, bool isRunning)
        {
            bool prefix = name.StartsWith(key, StringComparison.Ordinal);
            int group = prefix || (" " + name).Contains(" " + key, StringComparison.Ordinal) ? 0 : key.Length >= 3 && name.Contains(key, StringComparison.Ordinal) ? 1 : 2;
            return group == 2 ? null : (group, isRunning ? 0 : 1, name.Length, prefix ? 0 : 1);
        }
        return running.Select(r => (Rank: r.Keys.Select(k => Rank(k, true)).Min(), Match: ((RunningApp?)r, (InstalledApp?)null)))
            .Concat(installed.Select(a => (Rank: a.Keys.Select(k => Rank(k, false)).Min(), Match: ((RunningApp?)null, (InstalledApp?)a))))
            .Where(c => c.Rank is not null).OrderBy(c => c.Rank).Select(c => ((RunningApp?, InstalledApp?)?)c.Match).FirstOrDefault();
    }

    /// <summary>Up to three names within a few typos of the query.</summary>
    private static List<string> Suggestions(string key, List<(string Name, IReadOnlyList<string> Keys)> apps)
    {
        if (key.Length < 2) return [];
        int limit = Math.Clamp((key.Length + 1) / 3, 1, 3);
        return [.. apps.DistinctBy(a => a.Name.ToLowerInvariant()).Select(a => (a.Name, Distance: a.Keys.Concat(a.Keys.SelectMany(k => k.Split(' '))).Min(k => Distance(key, k))))
            .Where(a => a.Distance <= limit).OrderBy(a => a.Distance).ThenBy(a => a.Name.Length).ThenBy(a => a.Name, StringComparer.Ordinal).Take(3).Select(a => a.Name)];
    }

    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            var row = new int[b.Length + 1];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++) row[j] = Math.Min(Math.Min(previous[j], row[j - 1]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = row;
        }
        return previous[^1];
    }

    // ---- What a target is

    /// <summary>The web page `target` names ("https://…", or a bare domain such as youtube.com), or null.</summary>
    public static Uri? WebUrl(string target)
    {
        var query = target.Trim(Quotes);
        if (query.Length == 0 || LocalPath(query) is not null) return null;
        return ExplicitUrl(query) is { } url ? url.Scheme is "http" or "https" ? url : null : BareDomain(query);
    }

    [GeneratedRegex(@"^[A-Za-z]:([\\/]|$)")] private static partial Regex Drive();
    [GeneratedRegex(@"^[A-Za-z0-9.\-]+:[0-9]{1,5}(?:[/?#].*)?$")] private static partial Regex HostAndPort();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*:")] private static partial Regex Scheme();

    /// <summary>The full path of `C:\…`, `\\server\…`, `~\…`, `%APPDATA%\…` or `file:///…`.</summary>
    private static string? LocalPath(string query)
    {
        try
        {
            if (query.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return Uri.TryCreate(query, UriKind.Absolute, out var file) ? Path.GetFullPath(file.LocalPath) : null;
            var path = query is ['~', '\\' or '/', ..] ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + query[1..] : query.StartsWith('%') ? Environment.ExpandEnvironmentVariables(query) : query;
            return Drive().IsMatch(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ? Path.GetFullPath(path) : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static Uri? ExplicitUrl(string query)
    {
        if (query.Any(char.IsWhiteSpace)) return null;
        // "localhost:3000/app" would otherwise have the scheme "localhost".
        if (HostAndPort().IsMatch(query))
        {
            var host = query[..query.IndexOf(':')].ToLowerInvariant();
            return MakeUrl((host == "localhost" || host.All(c => char.IsAsciiDigit(c) || c == '.') ? "http://" : "https://") + query);
        }
        return Scheme().IsMatch(query) ? MakeUrl(query) : null;
    }

    private static Uri? BareDomain(string query)
    {
        if (query.Any(char.IsWhiteSpace) || !query.Contains('.') || query.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || FileNameCheck.LooksLikeFileName(query)) return null;
        var host = query[..(query.IndexOfAny(['/', '?', '#']) is var end and >= 0 ? end : query.Length)];
        host = host[(host.LastIndexOf('@') + 1)..].Split(':')[0];
        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(l => l.Length == 0 || !l.All(c => char.IsLetterOrDigit(c) || c == '-'))) return null;
        bool ip = labels.Length == 4 && labels.All(l => byte.TryParse(l, out _));
        return ip || (labels[^1].Length is >= 2 and <= 24 && labels[^1].All(char.IsLetter)) ? MakeUrl((ip ? "http://" : "https://") + query) : null;
    }

    private static Uri? MakeUrl(string text) => Uri.TryCreate(text, UriKind.Absolute, out var url) ? url : null;

    // ---- Windows

    /// <summary>The exe that opens a URL or file; null when Windows would ask or a Store app does it.</summary>
    private static unsafe string? Handler(string target)
    {
        if (Directory.Exists(target)) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var association = Drive().IsMatch(target) || target.StartsWith('\\') ? Path.GetExtension(target) : target[..target.IndexOf(':')];
        if (association.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return target;
        if (association.Length == 0) return null;
        Span<char> buffer = stackalloc char[1024];
        uint length = (uint)buffer.Length;
        return PInvoke.AssocQueryString(ASSOCF.ASSOCF_NONE, ASSOCSTR.ASSOCSTR_EXECUTABLE, association, "open", buffer, ref length).Succeeded && length > 1 ? new string(buffer[..(int)(length - 1)]) : null;
    }

    /// <summary>Starts `info` or activates the running app, then helps the expected window to the front and waits for it.</summary>
    internal static async Task<Landing> StartAsync(ProcessStartInfo? info, RunningApp? running, string? handler, Func<AppIdentity, bool>? isIt, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var wait = TimeSpan.FromSeconds(3);
        if (running is not null)
        {
            bool front = await WindowActivator.ActivateAsync(running.Window, wait, cancel);
            cancel.ThrowIfCancellationRequested();
            return new(front, running.App.Pid, running.App.Name);
        }
        var before = Win.TopLevel(Win.IsShown).ToHashSet();
        PInvoke.AllowSetForegroundWindow(PInvoke.ASFW_ANY);
        using var process = await Task.Run(() => ProgramStart.Start(info!), CancellationToken.None);
        AppIdentity? found = null;
        bool Matches(HWND h) => Win.Pid(h) != Win.OwnPid && AppIdentity.Of((int)Win.AppPid(h)) is { } a && (isIt?.Invoke(a) ?? !before.Contains(h));
        long started = Stopwatch.GetTimestamp(), pushed = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var front = Win.Root(Win.Foreground);
            // An unexpected but new window in front is what this start brought up: a launcher, a sign-in window, another edition of the app.
            // An old window counts only when no new one comes: Explorer also owns the desktop, and shows another folder until the new window is there.
            bool late = Stopwatch.GetElapsedTime(started).TotalMilliseconds > 600;
            if (!front.IsNull && Win.IsAppWindow(front) && (late && Matches(front) || Win.Pid(front) != Win.OwnPid && !before.Contains(front)))
                return AppIdentity.Of((int)Win.AppPid(front)) is { } app ? new(true, app.Pid, app.Name) : new(true, null, null);
            // The newest window of the app that isn't in front yet. An old one only after a moment: the app may be opening another.
            var window = Win.TopLevel(h => Win.IsAppWindow(h) && (late || !before.Contains(h)) && Matches(h)).FirstOrDefault();
            if (!window.IsNull)
            {
                found = AppIdentity.Of((int)Win.AppPid(window));
                if (pushed == 0 || Stopwatch.GetElapsedTime(pushed).TotalMilliseconds > 200) { WindowActivator.TryActivate(window); pushed = Stopwatch.GetTimestamp(); }
            }
            if (Stopwatch.GetElapsedTime(started) >= wait) return new(false, found?.Pid, found?.Name);
            await Task.Delay(25, cancel);
        }
    }

    /// <summary>The app in front when it is a browser, so a page can load in its current tab.</summary>
    internal static FrontBrowser? BrowserInFront(FrontApp? front) =>
        front is not null && KnownApps.Canonical(front.AppId) is { } id && KnownApps.BrowserAppIds.Contains(id) ? new(front.Name, front.Pid, AppIdentity.Of(front.Pid)?.ExePath) : null;
}
