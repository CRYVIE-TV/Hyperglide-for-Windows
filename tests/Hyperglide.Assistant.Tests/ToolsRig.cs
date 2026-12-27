using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Tools;
using Hyperglide.Mail;
namespace Hyperglide.Assistant.Tests;

/// <summary>The tools with real files in a folder of their own beside the tests; not in Temp, which lies in AppData and is forbidden to them.</summary>
internal sealed partial class ToolsRig : IDisposable
{
    // By its real name, as the tools tell it.
    public readonly string Root = new PcCare().LookAt(Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "tools-" + Guid.NewGuid().ToString("N"))).FullName)!.Path;
    public readonly FakeHost Host = new();
    public readonly ToolsFeature It;
    public readonly FakeCalendar Calendar = new();
    public readonly FakeService Web = new();
    public readonly CarePlaces Places;
    public readonly List<string> Asked = [];
    public bool Yes = true;
    public Action? OnAsk;
    public string Home => Path.Combine(Root, "users", "me");
    public string Documents => Path.Combine(Home, "Documents");
    public string Downloads => Path.Combine(Home, "Downloads");

    public ToolsRig()
    {
        Directory.CreateDirectory(Downloads); Directory.CreateDirectory(Documents); Directory.CreateDirectory(Path.Combine(Root, "users", "other")); Directory.CreateDirectory(Path.Combine(Root, "programs"));
        Places = new(Home, [Path.Combine(Root, "programs")], [Downloads, Documents]);
        It = Make();
        Host.OwnTools = [.. It.Tools];
    }
    public ToolsFeature Make() => new(Host, new FileDesk(new PcCare(), Places) { AsksWindows = false }, new ConnectionCaller(Web) { Patience = TimeSpan.FromMilliseconds(400) }) { Calendar = Calendar, Zone = InitiativeRig.Warsaw };
    public string File(string name, string text = "text") { var path = Path.Combine(Downloads, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); System.IO.File.WriteAllText(path, text); return path; }
    /// <summary>Gives an empty folder a mark like that of one kept in step with a cloud: a reparse point that is no link.</summary>
    public static void MarkAsSynced(string folder)
    {
        using var handle = CreateFileW(folder, 0x40000000, 7, 0, 3, 0x02200000, 0);
        byte[] mark = [0x27, 0, 0, 0x90, 4, 0, 0, 0, 1, 2, 3, 4]; // IO_REPARSE_TAG_STORAGE_SYNC_FOLDER, four bytes of data.
        if (!DeviceIoControl(handle, 0x900A4, mark, (uint)mark.Length, 0, 0, out _, 0)) throw new System.ComponentModel.Win32Exception();
    }
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeviceIoControl(SafeFileHandle file, uint code, byte[] data, uint size, nint into, uint room, out uint got, nint overlapped);
    public string At(string name) => Path.Combine(Downloads, name);
    public FeatureRow Row(string id) => It.Card!.Rows.First(r => r.Id == id);
    public void Switch(string id, bool on = true) => ((FeatureRow.Toggle)Row(id)).Set(on);
    public Task<string> Use(string tool, params string[] a) => Host.Tools.RunAsync(tool, a, q => { Asked.Add(q); OnAsk?.Invoke(); return Yes ? Task.CompletedTask : throw new OperationCanceledException("declined"); }, default);
    public Task<ToolException> Refused(string tool, params string[] a) => Assert.ThrowsAsync<ToolException>(() => Use(tool, a));
    public void Dispose()
    {
        It.Dispose(); Host.Dispose();
        foreach (var f in new DirectoryInfo(Root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)) if ((f.Attributes & FileAttributes.ReparsePoint) == 0) f.Attributes = FileAttributes.Normal;
        Directory.Delete(Root, true);
    }
}

internal sealed class FakeCalendar : ICalendar
{
    public bool HasClient { get; set; } = true;
    public MailPhase Phase { get; set; } = MailPhase.Ready;
    public string Problem { get; set; } = "";
    public string Account => "me@example.com";
    public bool CanWrite { get; set; } = true;
    public List<CalendarEvent> Events = [];
    public readonly List<string> Done = [];
    public readonly List<(DateTimeOffset From, DateTimeOffset To, string Words)> Listed = [];
    public CalendarDraft? Last;
    public MailException? Fails;
    public Task ConnectAsync(bool toWrite) { Done.Add("connect " + toWrite); return Task.CompletedTask; }
    public void CancelConnecting() => Done.Add("cancel");
    public Task DisconnectAsync() { Done.Add("disconnect"); Phase = MailPhase.Off; Changed?.Invoke(); return Task.CompletedTask; }
    public event Action? Changed;
    public Task<IReadOnlyList<CalendarEvent>> ListAsync(DateTimeOffset from, DateTimeOffset to, string words, CancellationToken cancel) { Listed.Add((from, to, words)); return Fails is { } e ? Task.FromException<IReadOnlyList<CalendarEvent>>(e) : Task.FromResult<IReadOnlyList<CalendarEvent>>([.. Events]); }
    private Task<CalendarEvent> Do(string what, CalendarDraft? d, CalendarEvent e) { if (Fails is { } x) return Task.FromException<CalendarEvent>(x); Done.Add(what); Last = d; return Task.FromResult(e); }
    public Task<CalendarEvent> AddAsync(CalendarDraft d) => Do("add " + d.Title, d, new("new", "1", d.Title!, d.Start!.Value, d.End!.Value, d.IsAllDay, d.Place!, d.Notes!, false, 0));
    public Task<CalendarEvent> ChangeAsync(CalendarEvent old, CalendarDraft d) => Do("change " + old.Id, d, old);
    public Task RemoveAsync(CalendarEvent old) => Do("remove " + old.Id, null, old);
}

internal sealed class FakeService : HttpMessageHandler
{
    public readonly List<(string Method, string Url, string Body, string Secret)> Asked = [];
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("fine") });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        Asked.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel), request.Headers.TryGetValues("X-Key", out var v) ? string.Concat(v) : ""));
        return await Answer(request, cancel);
    }
}
