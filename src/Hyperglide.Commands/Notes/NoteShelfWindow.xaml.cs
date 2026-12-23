using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
namespace Hyperglide.Commands;

/// <summary>The dark window of the Shelf. All state is in NoteShelf; this draws it.</summary>
internal partial class NoteShelfWindow : Window, IShelfWindow
{
    public sealed record RowView(ShelfRow Row)
    {
        public ClipNote Note => Row.Note;
        public string Label => LabelOf(Row);
        public string Source => Note.Source.Length > 0 ? Note.Source : Note.KindName;
        public string Spoken => $"{Label}. {Note.Title}. {Source}";
    }
    private static string LabelOf(ShelfRow row) => L10n.Format(row.Note.HasImage ? "notes.row.position_image" : "notes.row.position_text", row.Position, row.TypePosition);

    private readonly NoteShelf shelf;
    private bool rendering, inCapture;
    private ClipNote? shown;
    /// <summary>What the question or the editor in front does on OK. It returns a problem to show there, or null to close.</summary>
    private Func<Task<string?>>? onOk;
    private bool showsProblem;

    public NoteShelfWindow(NoteShelf shelf)
    {
        this.shelf = shelf;
        InitializeComponent();
        shelf.Changed += Render;
        LocalizedStrings.Shared.PropertyChanged += OnLanguage;
        Closed += (_, _) => { shelf.Changed -= Render; LocalizedStrings.Shared.PropertyChanged -= OnLanguage; };
        Scroll.SizeChanged += (_, _) => Picture.MaxHeight = Math.Max(120, Scroll.ActualHeight - 96);
        SourceInitialized += (_, _) => { Dark(); ApplyCapture(); };
        Render();
    }

    private void OnLanguage(object? sender, EventArgs e) { shown = null; Render(); }

    public bool ShownInCapture { set { inCapture = value; ApplyCapture(); } }
    private void ApplyCapture()
    {
        // WDA_EXCLUDEFROMCAPTURE: recordings and screenshots show what is behind the window.
        if (new WindowInteropHelper(this).Handle is var handle and not 0) SetWindowDisplayAffinity(handle, inCapture ? 0u : 0x11);
    }
    private void Dark()
    {
        int on = 1, color = 0x00110F0E;
        var handle = new WindowInteropHelper(this).Handle;
        DwmSetWindowAttribute(handle, 20, ref on, 4);
        DwmSetWindowAttribute(handle, 35, ref color, 4);
    }

    public void Present()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void Render()
    {
        if (rendering) return;
        rendering = true;
        try
        {
            Title = L10n.Format("notes.window_title", ProductName.Display);
            Count.Text = shelf.Notes.Count.ToString();
            if (Search.Text != shelf.Query) Search.Text = shelf.Query;
            SearchHint.Visibility = On(shelf.Query.Length == 0);
            ClearSearch.Visibility = On(shelf.Query.Length > 0);
            (shelf.Filter switch { NoteScope.Images => Images, NoteScope.Texts => Texts, _ => All }).IsChecked = true;
            var rows = shelf.VisibleRows;
            var selected = shelf.SelectedRow(rows);
            var views = rows.Select(r => new RowView(r)).ToList();
            if (Rows.ItemsSource is not List<RowView> old || !old.SequenceEqual(views)) Rows.ItemsSource = views;
            Rows.SelectedIndex = views.FindIndex(v => v.Row == selected);
            if (Rows.SelectedItem is { } item) Rows.ScrollIntoView(item);
            Detail.Visibility = On(selected is not null);
            Empty.Visibility = On(selected is null);
            if (selected is null) { shown = null; RenderEmpty(); } else RenderNote(selected);
            if (shelf.Problem is { } problem && !showsProblem)
            {
                showsProblem = true;
                Ask(L10n.Tr("notes.alert.error_title"), problem, L10n.Tr("notes.ok"), null, () => Task.FromResult<string?>(null));
            }
        }
        finally { rendering = false; }
    }
    private static Visibility On(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void RenderEmpty()
    {
        bool none = shelf.Notes.Count == 0;
        EmptyIcon.Text = none ? "\uE8A4" : shelf.Query.Length > 0 ? "\uE721" : "\uE71C";
        EmptyTitle.Text = L10n.Tr(none ? "notes.empty.title" : "notes.empty.no_matches");
        EmptyText.Visibility = On(none);
        EmptyText.Text = string.Join('\n', new[] { "subtitle", "example1", "example2", "example3", "example4" }.Select(k => L10n.Tr("notes.empty." + k)));
        EmptyButton.Visibility = On(!none);
        EmptyButton.Content = L10n.Tr(shelf.Filter != NoteScope.All ? "notes.empty.show_all" : "notes.empty.clear_search");
    }

    private void RenderNote(ShelfRow row)
    {
        var note = row.Note;
        HeadingIcon.Text = note.Glyph;
        HeadingKind.Text = note.KindName;
        HeadingPosition.Text = LabelOf(row);
        bool copied = shelf.CopiedId == note.Id;
        Copy.Content = (copied ? "✓  " : "") + L10n.Tr(copied ? "notes.detail.copied" : note.HasImage ? "notes.detail.copy_image" : "notes.detail.copy_text");
        if (shown == note) return;
        bool newImage = shown?.Id != note.Id;
        shown = note;
        Edit.Visibility = On(!note.HasImage);
        Attach.Visibility = On(note.HasImage && shelf.OnAttachToT3 is not null);
        CaptionButton.Visibility = On(note.HasImage);
        CaptionButton.Content = L10n.Tr(note.HasCaption ? "notes.detail.edit_help" : "notes.detail.add_caption");
        Caption.Text = note.Caption;
        Caption.Visibility = On(note.HasCaption);
        Quote.Text = note.Quote;
        QuoteCard.Visibility = On(note.Quote.Length > 0);
        Meta.Text = string.Join("  ·  ", new[] { note.Source, note.Created.LocalDateTime.ToString("d MMMM yyyy, HH:mm", L10n.Culture) }.Where(t => t.Length > 0));
        PictureFrame.Visibility = On(note.HasImage);
        if (!note.HasImage) { Missing.Visibility = Visibility.Collapsed; Picture.Source = null; }
        else if (newImage) _ = LoadPicture(note);
        if (newImage) Scroll.ScrollToTop();
    }

    private async Task LoadPicture(ClipNote note)
    {
        Picture.Source = null;
        Missing.Visibility = Visibility.Collapsed;
        Attach.IsEnabled = false;
        System.Windows.Media.Imaging.BitmapSource? image = null;
        try
        {
            var data = await shelf.Archive.ImageAsync(note.Id);
            image = await Task.Run(() => Hyperglide.Commands.Images.Decode(data));
        }
        catch (NoteException) { }
        if (shown?.Id != note.Id) return;
        Picture.Source = image;
        Attach.IsEnabled = image is not null;
        Missing.Visibility = On(image is null);
        PictureFrame.Visibility = On(image is not null);
    }

    // ---- The question, the editor and the error in front of everything

    private void Ask(string title, string? text, string ok, string? cancel, Func<Task<string?>> action, string? draft = null)
    {
        onOk = action;
        CoverTitle.Text = title;
        CoverText.Text = text;
        CoverText.Visibility = On(!string.IsNullOrEmpty(text));
        CoverField.Visibility = On(draft is not null);
        Editor.Text = draft ?? "";
        AutomationProperties.SetName(Editor, title);
        CoverError.Visibility = Visibility.Collapsed;
        CoverOk.Content = ok;
        CoverOk.IsEnabled = true;
        CoverCancel.Content = cancel;
        CoverCancel.Visibility = On(cancel is not null);
        Side.IsEnabled = Detail.IsEnabled = false;
        Cover.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => { if (draft is null) CoverOk.Focus(); else { Editor.Focus(); Editor.CaretIndex = Editor.Text.Length; } });
    }
    private void CloseCover()
    {
        Cover.Visibility = Visibility.Collapsed;
        Side.IsEnabled = Detail.IsEnabled = true;
        onOk = null;
        if (showsProblem) { showsProblem = false; shelf.Report(null); }
    }
    private void OnCoverCancel(object sender, RoutedEventArgs e) => CloseCover();
    private async void OnCoverOk(object sender, RoutedEventArgs e)
    {
        if (onOk is not { } action) return;
        CoverOk.IsEnabled = false;
        var problem = await Try(action);
        CoverOk.IsEnabled = true;
        if (problem is null) { CloseCover(); return; }
        CoverError.Text = problem;
        CoverError.Visibility = Visibility.Visible;
    }
    private static async Task<string?> Try(Func<Task<string?>> action)
    {
        try { return await action(); }
        catch (Exception e) when (e is LocalCommandException or IOException or UnauthorizedAccessException) { return e.Message; }
    }

    private void EditNote(ClipNote note) => Ask(L10n.Tr(note.Kind == NoteKind.Text ? "notes.editor.note_title" : "notes.editor.caption_title"), null, L10n.Tr("notes.editor.save"), L10n.Tr("notes.editor.cancel"),
        async () => { await shelf.SaveAsync(note with { Caption = Editor.Text.ReplaceLineEndings("\n").Trim() }); return null; }, note.Caption);

    private void OnNew(object sender, RoutedEventArgs e) => EditNote(new ClipNote { Kind = NoteKind.Text });
    private void OnEdit(object sender, RoutedEventArgs e) { if (shelf.Selected is { } note) EditNote(note); }
    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (shelf.Selected is { } note)
            Ask(L10n.Tr("notes.alert.trash_title"), note.Title, L10n.Tr("notes.alert.trash_confirm"), L10n.Tr("notes.alert.cancel"), async () => { await shelf.RemoveAsync(note); return null; });
    }
    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (shelf.Selected is { } note && await Try(async () => { await shelf.CopyAsync(note); return null; }) is { } problem) shelf.Report(problem);
    }
    private void OnAttach(object sender, RoutedEventArgs e) => shelf.OnAttachToT3?.Invoke();
    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (shelf.Selected is not { } note) return;
        try { using var _ = ProgramStart.Start(new("explorer.exe", $"/select,\"{shelf.Archive.Folder(note.Id)}\"") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception x) { shelf.Report(x.Message); }
    }

    private void OnSearch(object sender, TextChangedEventArgs e) { if (!rendering) shelf.Query = Search.Text; }
    private void OnClearSearch(object sender, RoutedEventArgs e) { shelf.Query = ""; Search.Focus(); }
    private void OnShowAll(object sender, RoutedEventArgs e) { shelf.Filter = NoteScope.All; shelf.Query = ""; }
    private void OnFilter(object sender, RoutedEventArgs e) => shelf.Filter = sender == Images ? NoteScope.Images : sender == Texts ? NoteScope.Texts : NoteScope.All;
    private void OnRow(object sender, SelectionChangedEventArgs e) { if (!rendering && Rows.SelectedItem is RowView row) shelf.Select(row.Note.Id); }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        bool covered = Cover.Visibility == Visibility.Visible;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (covered) CloseCover(); else Close();
        }
        else if (covered && e.Key == Key.Enter && (CoverField.Visibility != Visibility.Visible || Keyboard.Modifiers == ModifierKeys.Control) && !CoverCancel.IsKeyboardFocused)
        {
            e.Handled = true;
            OnCoverOk(this, e);
        }
        else if (!covered && Keyboard.Modifiers == ModifierKeys.Control && e.Key is (Key.N or Key.F))
        {
            e.Handled = true;
            if (e.Key == Key.N) OnNew(this, e); else Search.Focus();
        }
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
