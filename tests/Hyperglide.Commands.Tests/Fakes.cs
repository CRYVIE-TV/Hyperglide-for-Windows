using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Hyperglide.Commands.Tests;

/// <summary>Runs a test on one thread, as the app's UI thread does.</summary>
internal static class Ui
{
    private sealed class Context : SynchronizationContext
    {
        public readonly BlockingCollection<(SendOrPostCallback, object?)> Work = [];
        public override void Post(SendOrPostCallback d, object? state) { try { Work.Add((d, state)); } catch (InvalidOperationException) { } }
    }
    public static void Run(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var context = new Context();
            SynchronizationContext.SetSynchronizationContext(context);
            var task = test();
            task.ContinueWith(_ => context.Work.CompleteAdding(), TaskScheduler.Default);
            foreach (var (work, state) in context.Work.GetConsumingEnumerable()) work(state);
            failure = task.Exception?.InnerException;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(60_000)) Assert.Fail("The test hangs");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }
    public static async Task Until(Func<bool> condition, string? about = null)
    {
        for (int i = 0; i < 500; i++) { if (condition()) return; await Task.Delay(10); }
        Assert.Fail("Never happened: " + about);
    }
}

/// <summary>A private clipboard.</summary>
internal sealed class FakeClipboard : ICommandClipboard
{
    public uint Sequence { get; private set; } = 7;
    public List<ClipboardItem> Items = [];
    public bool FailsToWrite, Unreadable;
    /// <summary>For so many tries another app holds it.</summary>
    public int BusyFor;
    public Action? AfterWrite;
    public int Writes;
    public void Set(params ClipboardItem[] items) { Items = [.. items]; Sequence++; }
    public void SetText(string text) => Set(ClipboardFormats.Text(text));
    public string? Text => ClipboardFormats.TextOf(Items);
    public Task<IReadOnlyList<ClipboardItem>?> ReadAsync() => Task.FromResult<IReadOnlyList<ClipboardItem>?>(Unreadable ? null : [.. Items]);
    public ClipboardWrite Write(IReadOnlyList<ClipboardItem> items, uint? expected = null)
    {
        if (expected is { } e && e != Sequence) return new(Sequence, false, false);
        if (BusyFor > 0) { BusyFor--; return new(Sequence, false, false); }
        Writes++;
        Sequence++;
        if (FailsToWrite) { FailsToWrite = false; Items = []; return new(Sequence, true, false); }
        Items = [.. items];
        var stamp = Sequence;
        AfterWrite?.Invoke();
        return new(stamp, true, true);
    }
    public bool Holds(ClipboardItem item) => Items.Any(i => i.Format == item.Format && i.Data.AsSpan().SequenceEqual(item.Data));
}

internal sealed class FakeInput : ICommandInput
{
    public uint UserInputs { get; set; }
    public bool ModifiersDown { get; set; }
    public readonly List<CommandKeys> Sent = [];
    public Action<CommandKeys>? OnSend;
    public bool Refuses;
    public bool Send(CommandKeys keys) { if (Refuses) return false; Sent.Add(keys); OnSend?.Invoke(keys); return true; }
}

/// <summary>A T3 Code with one empty message field.</summary>
internal sealed class FakeT3 : IT3Environment
{
    public static readonly T3FieldMetadata Prompt = new() { Role = "AXTextArea", Description = "Message composer", IsEnabled = true, IsValueSettable = true, CharacterCount = 0 };
    public static T3Recipient Empty => new(71) { IsFrontmost = true, DocumentId = "t3://app/thread/1", FieldId = "f1", Field = Prompt, AttachmentCount = 0, Window = 5 };

    public T3Recipient? Active = Empty, Current = Empty;
    public Func<T3Recipient?>? OnActive, OnInspect;
    public T3FieldMetadata? Focused = Prompt;
    public bool Front = true, PasteWorks = true, TextWorks = true, ImageWorks = true, CopyWorks = true;
    public T3CaptionResult Caption = T3CaptionResult.Verified;
    public string? NewDraft = "d2";
    public Exception? OpenFailure;
    public Action? OnOpen, OnImage;
    public Func<Task>? BeforeOpen;
    public readonly List<string> Log = [];
    public uint UserInputs { get; set; }

    public async Task<(int Pid, bool IsFrontmost)> OpenOrActivateAsync(CancellationToken cancel)
    {
        Log.Add("open");
        if (BeforeOpen is not null) await BeforeOpen();
        if (OpenFailure is not null) throw OpenFailure;
        OnOpen?.Invoke();
        return (71, Front);
    }
    public Task<bool> WaitUntilFrontmostAsync(int pid, TimeSpan timeout, CancellationToken cancel) { Log.Add("wait"); return Task.FromResult(Front); }
    public Task<T3FieldMetadata?> InspectFocusedFieldAsync(int pid, CancellationToken cancel) => Task.FromResult(Focused);
    public Task<bool> PasteIntoEmptyPromptAsync(string draft, int pid, CancellationToken cancel) { Log.Add("paste " + draft); return Task.FromResult(PasteWorks); }
    public bool CopyToClipboard(string text) { Log.Add("copy " + text); return CopyWorks; }
    public T3Recipient? ActiveRecipient() => OnActive is null ? Active : OnActive();
    public Task<string?> OpenNewDraftAsync(int pid, CancellationToken cancel) { Log.Add("new"); if (Current is not null && NewDraft is not null) Current = Current with { DraftId = NewDraft }; return Task.FromResult(NewDraft); }
    public Task<T3Recipient?> InspectRecipientAsync(int pid, string? draftId, CancellationToken cancel) => Task.FromResult(OnInspect is null ? Current : OnInspect());
    public Task<bool> InsertTextAsync(string text, int pid, string? draftId, NoteInsertion? insertion, CancellationToken cancel) =>
        Task.FromResult((insertion?.Perform(() => { Log.Add("text " + text); return true; }, cancel) ?? Did("text " + text)) && TextWorks);
    private bool Did(string what) { Log.Add(what); return true; }
    public Task<bool> InsertImageAsync(byte[] png, int pid, string? draftId, NoteInsertion insertion, CancellationToken cancel)
    {
        bool done = insertion.Perform(() => Did("image"), cancel);
        if (done && ImageWorks && Current is not null) Current = Current with { AttachmentCount = 1 };
        OnImage?.Invoke();
        return Task.FromResult(done && ImageWorks);
    }
    public Task<T3CaptionResult> InsertCaptionAsync(string caption, int pid, string? draftId, NoteInsertion insertion, CancellationToken cancel) =>
        Task.FromResult(insertion.Perform(() => Did("caption " + caption), cancel) ? Caption : T3CaptionResult.TargetChanged);
    public string Said => string.Join("|", Log);
}

internal sealed class FakeHost : ILocalCommandHost
{
    public AppSettings Settings { get; } = MakeSettings();
    public static AppSettings MakeSettings() => new() { Model = "sonnet", AiActivationState = AIActivationState.Activated };
    public readonly List<string> Log = [], Questions = [];
    public string? ModelProblem, EffortProblem;
    public TaskCompletionSource<string?>? ModelGate;
    /// <summary>Null: the question waits for Gate.</summary>
    public bool? Answers = true;
    public TaskCompletionSource<bool>? Gate;
    public Action? OnQuestion;
    public bool IsTaskRunning { get; set; }

    public async Task<string?> SelectModelAsync(string modelId)
    {
        Log.Add("model " + modelId);
        var problem = ModelGate is null ? ModelProblem : await ModelGate.Task;
        if (problem is null) Settings.Model = modelId;
        return problem;
    }
    public string? SelectEffort(string level) { Log.Add("effort " + level); return EffortProblem; }
    public void OpenSettings(SettingsSection? section) => Log.Add("settings");
    public void NewConversation() => Log.Add("new");
    public void SetConversation(bool on) => Log.Add("conversation " + on);
    public void HideBar() => Log.Add("hide");
    public void ClearDrawings() => Log.Add("clear");
    public void StopTask() => Log.Add("stop");
    public void SubmitToAgent(string instruction) => Log.Add("agent " + instruction);
    public Task<bool> ConfirmAsync(string question)
    {
        Questions.Add(question);
        OnQuestion?.Invoke();
        if (Answers is { } answer) return Task.FromResult(answer);
        Gate = new();
        return Gate.Task;
    }
}

internal sealed class MemorySecrets : ISecretStore
{
    public readonly Dictionary<string, string> Values = [];
    public string? Read(string name) => Values.GetValueOrDefault(name);
    public void Write(string name, string secret) => Values[name] = secret;
    public void Delete(string name) => Values.Remove(name);
}

/// <summary>An archive in a folder of its own. "Deleting" removes for good: a test never fills the user's Recycle Bin.</summary>
internal sealed class Notebook : IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "hyperglide-tests-" + Guid.NewGuid());
    public readonly NoteArchive Archive;
    public readonly FakeClipboard Board = new();
    public readonly FakeInput Input = new();
    public readonly FakeT3 T3 = new();
    public readonly NoteShelf Shelf;
    public NoteContents Captured = new();
    public Func<Task>? DuringCapture;
    public bool AllowsScreen = true;
    public FieldPasteEnvironment Field;
    /// <summary>The user's text field, as every look finds it.</summary>
    public FieldLook Look = Fields.Look();
    public sealed class Window(NoteShelf shelf) : IShelfWindow
    {
        public int Presented;
        public NoteShelf Shelf => shelf;
        public bool InCapture;
        public void Present() => Presented++;
        public void Close() => Closed?.Invoke(this, EventArgs.Empty);
        public bool ShownInCapture { set => InCapture = value; }
        public event EventHandler? Closed;
    }
    public Window? Shown;

    public Notebook()
    {
        Archive = new(Root, folder => Directory.Delete(folder, true));
        Field = Fields.Environment(Input, Board, () => Look);
        Shelf = new(Archive, Board, T3, Field, async (_, _) => { if (DuringCapture is not null) await DuringCapture(); return Captured; }, () => AllowsScreen)
        {
            MakeWindow = s => Shown = new(s), SourceName = () => "Edytor",
        };
        Board.SetText("Zachowaj");
    }
    public static readonly DateTimeOffset Day = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public async Task<ClipNote> Add(int second, NoteKind kind, string caption = "", string quote = "", bool? image = null, string source = "")
    {
        var note = new ClipNote { Created = Day.AddSeconds(second), Kind = kind, Caption = caption, Quote = quote, HasImage = image ?? kind == NoteKind.Screen, Source = source };
        await Archive.SaveAsync(note, note.HasImage ? Jpeg() : null);
        return note;
    }
    /// <summary>From the newest: image 1, text 1, image 2, text 2.</summary>
    public async Task<ClipNote[]> Mixed() => [await Add(40, NoteKind.Screen, "Wykres"), await Add(30, NoteKind.Text, "Pierwszy tekst"), await Add(20, NoteKind.Screen, ""), await Add(10, NoteKind.Selection, "Dopisek", "Cytat")];

    private static byte[]? jpeg;
    public static byte[] Jpeg() => jpeg ??= Encode(new JpegBitmapEncoder(), 8, 6);
    public static byte[] Encode(BitmapEncoder encoder, int width, int height)
    {
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, new byte[width * height * 4], width * 4)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
    public void Dispose() { try { Directory.Delete(Root, true); } catch (DirectoryNotFoundException) { } }
}

/// <summary>A text field in some app.</summary>
internal static class Fields
{
    public const string Element = "field";
    public static CommandTarget Place => new(42) { AppId = "notepad", Window = 9, Element = Element };
    public static FieldLook Look() => new()
    {
        Pid = 42, Window = 9, Element = Element, Role = "AXTextArea", Security = FieldSecurity.NotSecure, IsEditable = true, IsTerminalField = false, State = new(10, 4, 0),
    };
    /// <summary>ctrl+v adds the text of the clipboard at the caret.</summary>
    public static FieldPasteEnvironment Environment(FakeInput input, FakeClipboard board, Func<FieldLook> look, Func<FieldTextState?>? landed = null)
    {
        FieldTextState? after = null;
        input.OnSend += keys =>
        {
            int added = board.Text?.Length ?? 0;
            var old = look().State!;
            if (keys == CommandKeys.Paste) after = new(old.Length + added, old.SelectionLocation + added, 0);
        };
        return new(input, board)
        {
            Look = () => Task.FromResult(look()), Focus = () => { var l = look(); return new(l.Pid, l.Window, l.Element); },
            TextState = _ => Task.FromResult(landed is null ? after : landed()), LandWait = TimeSpan.FromMilliseconds(300), ImageRestoreDelay = TimeSpan.FromMilliseconds(60),
        };
    }
}
