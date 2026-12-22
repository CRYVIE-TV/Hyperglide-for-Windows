using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace Hyperglide.Commands.Tests;

/// <summary>The Shelf's real window, laid out without showing it.</summary>
public class WindowTests
{
    [Fact] public void The_window_draws_every_state() => Ui.Run(async () =>
    {
        using var n = new Notebook();
        var window = new NoteShelfWindow(n.Shelf);
        try
        {
            T Part<T>(string name) where T : class => (T)window.FindName(name);
            Assert.Equal(Visibility.Visible, Part<StackPanel>("Empty").Visibility);
            Assert.Equal(L10n.Tr("notes.empty.title"), Part<TextBlock>("EmptyTitle").Text);
            var m = await n.Mixed();
            await n.Shelf.ReloadAsync();
            Assert.Equal((4, 0), (Part<ListBox>("Rows").Items.Count, Part<ListBox>("Rows").SelectedIndex));
            Assert.Equal((Visibility.Collapsed, Visibility.Collapsed), (Part<Button>("Attach").Visibility, Part<Button>("Edit").Visibility)); // No way to T3 yet.
            await Ui.Until(() => Part<Image>("Picture").Source is not null);
            n.Shelf.Select(m[3].Id);
            Assert.Equal(("Cytat", "Dopisek", Visibility.Visible), (Part<TextBox>("Quote").Text, Part<TextBox>("Caption").Text, Part<Button>("Edit").Visibility));
            Part<TextBox>("Search").Text = "wykres";
            Assert.Equal(m[0], n.Shelf.Selected);
            Assert.Single(Part<ListBox>("Rows").Items);
            Part<TextBox>("Search").Text = "nic takiego";
            Assert.Equal(L10n.Tr("notes.empty.no_matches"), Part<TextBlock>("EmptyTitle").Text);
            n.Shelf.Report("Błąd");
            Assert.Equal((Visibility.Visible, "Błąd"), (Part<Grid>("Cover").Visibility, Part<TextBlock>("CoverText").Text));
        }
        finally { window.Close(); }
    });

    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);

    /// <summary>"shelf folder": shows the window for a moment and saves pictures of it, for a look by eye.</summary>
    internal static int Show(string folder)
    {
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                using var n = new Notebook();
                var picture = Notebook.Encode(new JpegBitmapEncoder(), 1280, 720);
                async Task Add(int s, NoteKind k, string source, string caption, string quote = "") { var note = new ClipNote { Created = Notebook.Day.AddHours(s), Kind = k, Source = source, Caption = caption, Quote = quote, HasImage = k == NoteKind.Screen }; await n.Archive.SaveAsync(note, note.HasImage ? picture : null); }
                await Add(1, NoteKind.Text, "Hyperglide", "Pomysł na odcinek: jak nagrywać ekran bez montażu i nie zwariować");
                await Add(2, NoteKind.Selection, "Edge", "Do sprawdzenia", "Zażółć gęślą jaźń. Drugi wiersz cytatu,\nktóry jest trochę dłuższy od pierwszego.");
                await Add(3, NoteKind.Clipboard, "", "", "npm run build");
                await Add(4, NoteKind.Screen, "OBS Studio", "Wykres sprzedaży za grudzień");
                NoteShelfWindow? window = null;
                n.Shelf.MakeWindow = s => window = new(s) { ShowActivated = false };
                n.Shelf.OnAttachToT3 = () => { };
                await n.Shelf.PerformAsync(new NoteCommand.Show());
                async Task Save(string name)
                {
                    await Task.Delay(400);
                    var root = (FrameworkElement)window!.Content;
                    var image = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    var visual = new DrawingVisual();
                    using (var d = visual.RenderOpen()) { d.DrawRectangle(window!.Background, null, new(root.RenderSize)); d.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new(root.RenderSize) }, null, new(root.RenderSize)); }
                    image.Render(visual);
                    var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
                    using var file = File.Create(Path.Combine(folder, name + ".png"));
                    encoder.Save(file);
                }
                await Save("image");
                GetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(window!).Handle, out uint affinity);
                Console.WriteLine("affinity " + affinity);
                n.Shelf.Select(n.Shelf.Notes[2].Id);
                await n.Shelf.CopyAsync(n.Shelf.Notes[2]);
                await Save("quote");
                ((Button)window!.FindName("Edit")).RaiseEvent(new(Button.ClickEvent));
                await Save("editor");
                n.Shelf.Query = "nic";
                n.Shelf.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }
}
