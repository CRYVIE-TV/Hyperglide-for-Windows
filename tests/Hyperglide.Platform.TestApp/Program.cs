using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

// The only window desktop tests may touch. Commands come as lines on standard input, answers go to standard output, so a test
// can check what really arrived without asking the code under test. The window closes when the test's pipe does.
static class Program
{
    static readonly TextBox Name = new() { Name = "NameField", Margin = new(4), Width = 260 }, Notes = new() { Name = "Notes", AcceptsReturn = true, AcceptsTab = false, Height = 80, Margin = new(4), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    static readonly PasswordBox Secret = new() { Name = "Secret", Margin = new(4), Width = 260 };
    static readonly List<string> Log = [];
    static WebView2? web;
    static ScrollViewer? scroller;
    static Window window = null!;

    [STAThread]
    static void Main(string[] args)
    {
        var app = new Application();
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; // Hardware rendering sometimes shows blank windows on the PC this was written on.
        window = new() { Title = "Hyperglide Test Window", Width = 760, Height = 640, Left = 120, Top = 120, Content = args.Contains("chat") ? Web(Chat) : args.Contains("profile") ? Web(Profile) : args.Contains("post") ? Web(Post) : args.Contains("web") ? Web() : args.Contains("drawn") ? new Drawn() : args.Contains("color") ? Color() : Form() };
        window.SourceInitialized += (_, _) => Say("handle " + new WindowInteropHelper(window).Handle);
        window.PreviewKeyDown += (_, e) => Log.Add("key " + (e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key));
        window.MouseWheel += (_, e) => Log.Add("wheel " + e.Delta);
        window.PreviewMouseWheel += (_, e) => Log.Add("wheel " + e.Delta);
        if (GetFileType(GetStdHandle(-10)) != 3) // Without a pipe, also when there is no console: started by the launcher test: nobody will close it.
        {
            var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            end.Tick += (_, _) => app.Shutdown();
            end.Start();
        }
        else new Thread(() => { while (Console.In.ReadLine() is { } line)
                if (line.StartsWith("js ")) window.Dispatcher.InvokeAsync(async () => Say(await web!.CoreWebView2.ExecuteScriptAsync(line[3..]))); // What the page itself holds.
                else window.Dispatcher.Invoke(() => Say(Answer(line))); window.Dispatcher.Invoke(app.Shutdown); }) { IsBackground = true }.Start();
        app.Run(window);
    }

    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int kind);
    [DllImport("kernel32.dll")] static extern int GetFileType(nint handle);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    static void Say(string s) { Console.Out.WriteLine(s); Console.Out.Flush(); }

    static string Answer(string line)
    {
        var (command, rest) = line.Split(' ', 2) is [var c, var r] ? (c, r) : (line, "");
        switch (command)
        {
            case "draw": ((Drawn)window.Content).Show(rest); return "ok";
            case "minimize": window.WindowState = WindowState.Minimized; return "ok";
            case "restore": window.WindowState = WindowState.Normal; window.Activate(); return "ok";
            case "text": return Convert.ToBase64String(Encoding.UTF8.GetBytes((rest == "secret" ? Secret.Password : rest == "notes" ? Notes.Text : Name.Text)));
            case "clear": Name.Clear(); Notes.Clear(); Secret.Clear(); Log.Clear(); return "ok";
            case "focus": (rest == "secret" ? (UIElement)Secret : rest == "notes" ? Notes : Name).Focus(); return "ok";
            case "log": return string.Join('|', Log);
            case "scroll": return ((int)(scroller?.VerticalOffset ?? 0)).ToString();
            case "hang": Say("ok"); Thread.Sleep(int.Parse(rest)); return "done";
            case "dialog": window.Dispatcher.BeginInvoke(Dialog); return "ok";
            case "page": web!.Focus(); web.CoreWebView2.PostWebMessageAsString(rest); return "ok";
            case "place": // left top width height, in pixels of the screen; "top": over every other window, like picture in picture.
                var to = rest.Split(' ');
                SetWindowPos(new WindowInteropHelper(window).Handle, to.Contains("top") ? -1 : -2, int.Parse(to[0]), int.Parse(to[1]), int.Parse(to[2]), int.Parse(to[3]), 0x10);
                return "ok";
            case "webready": return web?.CoreWebView2 is not null && loaded ? "yes" : "no";
            default: return "?";
        }
    }

    static void Dialog()
    {
        var d = new Window { Title = "Delete file?", Owner = window, Width = 360, Height = 180, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var delete = new Button { Content = "Delete", IsDefault = true, Margin = new(6) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new(6) };
        delete.Click += (_, _) => { Log.Add("deleted"); d.Close(); };
        d.Content = new StackPanel { Children = { new TextBlock { Text = "report.docx will be deleted permanently.", Margin = new(8) }, delete, cancel } };
        d.ShowDialog();
    }

    static UIElement Form()
    {
        var file = new MenuItem { Header = "_File", Items = { new MenuItem { Header = "_New" }, new MenuItem { Header = "_Open…" } } };
        var menu = new Menu { Items = { file, new MenuItem { Header = "_Edit", Items = { new MenuItem { Header = "Undo" } } } } };
        DockPanel.SetDock(menu, Dock.Top);
        var save = new Button { Content = "Save", Margin = new(4), Width = 120 };
        save.Click += (_, _) => Log.Add("saved");
        save.MouseDoubleClick += (_, _) => Log.Add("double");
        save.MouseRightButtonUp += (_, _) => Log.Add("right");
        var off = new Button { Content = "Not now", IsEnabled = false, Margin = new(4), Width = 120 };
        var check = new CheckBox { Content = "Send copies", IsChecked = true, Margin = new(4) };
        var combo = new ComboBox { Margin = new(4), Width = 200, ItemsSource = new[] { "Red", "Green", "Blue" }, SelectedIndex = 1 };
        System.Windows.Automation.AutomationProperties.SetName(combo, "Color");
        System.Windows.Automation.AutomationProperties.SetName(Name, "Full name");
        System.Windows.Automation.AutomationProperties.SetName(Secret, "Password");
        System.Windows.Automation.AutomationProperties.SetName(Notes, "Notes");
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 40, Width = 200, Margin = new(4) };
        System.Windows.Automation.AutomationProperties.SetName(slider, "Volume");
        var list = new ListBox { Height = 90, Margin = new(4) };
        for (int i = 1; i <= 60; i++) list.Items.Add("Row " + i);
        var panel = new StackPanel { Children = { new TextBlock { Text = "Order form", FontSize = 20, Margin = new(4) }, Name, Secret, Notes, new StackPanel { Orientation = Orientation.Horizontal, Children = { save, off, check } }, combo, slider, list } };
        for (int i = 1; i <= 40; i++) panel.Children.Add(new TextBlock { Text = "Paragraph " + i, Margin = new(4) });
        scroller = new() { Content = panel };
        return new DockPanel { Children = { menu, scroller } };
    }

    /// <summary>Draws everything itself and tells no one, like a game or a widget.</summary>
    sealed class Drawn : FrameworkElement
    {
        static readonly (string Text, Rect Place)[] Parts = [("Settings", new(40, 40, 160, 40)), ("Friends", new(40, 100, 160, 40)), ("Voice chat", new(40, 160, 160, 40)), ("Library", new(300, 40, 160, 40))];
        string view = "Home page";
        string? extra;
        public void Show(string text) { extra = text.Length == 0 ? null : text; InvalidateVisual(); }
        protected override void OnRender(DrawingContext d)
        {
            d.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 34, 40)), null, new(0, 0, ActualWidth, ActualHeight));
            void Write(string text, double x, double y, double size) => d.DrawText(new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new("Segoe UI"), size, Brushes.White, 1), new(x, y));
            foreach (var (text, place) in Parts) { d.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(60, 64, 74)), null, place); Write(text, place.X + 12, place.Y + 10, 15); }
            Write(view, 300, 200, 26);
            if (extra is not null) { d.DrawRectangle(Brushes.DarkGreen, null, new(300, 300, 160, 40)); Write(extra, 312, 310, 15); }
        }
        protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
        {
            var hit = Parts.FirstOrDefault(p => p.Place.Contains(e.GetPosition(this))).Text ?? "nothing";
            Log.Add("drawn " + hit);
            if (hit != "nothing") { view = hit + " page"; InvalidateVisual(); }
        }
    }

    static UIElement Color()
    {
        var grid = new UniformGrid { Rows = 1 };
        foreach (var c in new[] { Colors.White, Colors.Red, Colors.Lime, Colors.Blue, System.Windows.Media.Color.FromRgb(128, 128, 128) }) grid.Children.Add(new Border { Background = new SolidColorBrush(c) });
        return grid;
    }

    static bool loaded;
    /// <summary>Behaves like a profile on LinkedIn: buttons named like sending that only open the place to write, a search field with a text in it, and a page that changes all the time.</summary>
    const string Profile = """
        <!doctype html><title>(1) Ala Testowa</title><input role=combobox aria-label="Szukaj" value="ala"><h1>Ala Testowa</h1>
        <a id=link href="#" role=link aria-label="Wyślij wiadomość do Ala Testowa">Wiadomość</a> <button id=invite aria-label="Wyślij zaproszenie do Ala Testowa">Zaproś</button> <button id=send>Wyślij</button>
        <div id=box role=textbox contenteditable=true aria-multiline=true aria-label="Napisz wiadomość" style="border:1px solid;min-height:30px"></div><p id=live></p>
        <script>
        let n = 0; setInterval(() => { n++; live.textContent = `${n} zł, wpis ${n}`; document.title = `(${n}) Ala Testowa`; }, 40);
        for (const b of [link, invite, send]) b.addEventListener("click", e => { e.preventDefault(); chrome.webview.postMessage("pressed " + b.id); });
        chrome.webview.addEventListener("message", e => { if (e.data === "draft") box.textContent = "Tajne"; else if (e.data === "empty") box.textContent = ""; else if (e.data === "bob") { link.setAttribute("aria-label", "Wyślij wiadomość do Bob"); document.getElementById("invite").setAttribute("aria-label", "Wyślij zaproszenie do Bob"); } });
        </script>
        """;
    /// <summary>A post that is published beside a list, a clock and a title that change all the time.</summary>
    const string Post = """
        <!doctype html><title>(1) Forum</title><p id=clock></p><ul id=list style="height:120px;overflow:auto"></ul>
        <div><h2 id=where>Ogłoszenia</h2><textarea id=text aria-label="Treść">Spotkanie o 18</textarea> <button id=publish>Opublikuj</button></div>
        <script>
        let n = 0; setInterval(() => { n++; clock.textContent = `Online: ${n}`; document.title = `(${n}) Forum`; list.insertAdjacentHTML("afterbegin", `<li>Nowa wiadomość ${n}</li>`); }, 40);
        publish.addEventListener("click", () => chrome.webview.postMessage("pressed publish"));
        chrome.webview.addEventListener("message", e => { if (e.data === "where") where.textContent = "Wszyscy"; else if (e.data === "text") text.value = "Co innego"; });
        </script>
        """;
    /// <summary>Behaves like Discord: a long list, clocks and "is typing" that change all the time, a count in the title, a nameless field, and a field whose
    /// name says who gets the message. What Return sends goes to the log only.</summary>
    const string Chat = """
        <!doctype html><title>(1) @Ala - Discord</title><div role=textbox tabindex=0></div><input aria-label="Szukaj"><ul id=list style="height:260px;overflow:auto"></ul><p id=typing></p>
        <div id=to role=textbox contenteditable=true aria-multiline=true aria-label="Napisz na @Ala" style="border:1px solid;min-height:30px"></div>
        <div id=qs role=dialog aria-modal=true aria-label="Szybki przełącznik" style="display:none;position:fixed;left:40px;top:80px;background:#fff;border:1px solid;padding:8px">
        <input id=seek role=combobox aria-expanded=true aria-controls=qs-results-listbox aria-label="Szybki przełącznik"><ul id=qs-results-listbox role=listbox aria-label="Wyniki"></ul></div>
        <script>
        for (let i = 0; i < 900; i++) list.insertAdjacentHTML("beforeend", `<li><h3>Ala</h3><span>12:${i}</span><div>Wiadomość ${i} za ${i} zł</div></li>`);
        let n = 0;
        setInterval(() => { n++; typing.textContent = `Ala pisze ${n}`; document.title = `(${n}) @Ala - Discord`; list.insertAdjacentHTML("beforeend", `<li>Nowa ${n}</li>`); }, 40);
        to.addEventListener("keydown", e => { if (e.key !== "Enter") return; e.preventDefault(); chrome.webview.postMessage(`sent ${to.getAttribute("aria-label")}: ${to.textContent}`); to.textContent = ""; });
        const results = document.getElementById("qs-results-listbox");
        function hits(names) {
            results.innerHTML = names.map((x, i) => `<li role=option id=qs-option-${i} aria-selected=${i === 0}>${x}, znajomy</li>`).join("");
            if (names.length) seek.setAttribute("aria-activedescendant", "qs-option-0"); else seek.removeAttribute("aria-activedescendant");
        }
        document.addEventListener("keydown", e => { if (!e.ctrlKey || e.key !== "k") return; e.preventDefault(); qs.style.display = "block"; seek.value = ""; hits([]); seek.focus(); });
        seek.addEventListener("input", () => hits(seek.value ? ["Ola", "Ala", "Olek"].filter(x => x.toLowerCase().startsWith(seek.value.toLowerCase())) : []));
        seek.addEventListener("keydown", e => {
            if (e.key !== "Enter" || !results.firstChild) return;
            e.preventDefault();
            const who = results.firstChild.textContent.split(",")[0];
            chrome.webview.postMessage(`jump ${who}`); qs.style.display = "none"; to.setAttribute("aria-label", `Napisz na @${who}`); to.focus();
        });
        chrome.webview.addEventListener("message", e => { if (e.data === "other") hits(["Olek"]); else if (e.data === "field") qs.insertAdjacentHTML("beforeend", "<input aria-label=Komentarz>"); else if (e.data === "bob") to.setAttribute("aria-label", "Napisz na @Bob"); else if (e.data === "more") to.textContent += " i jeszcze"; else to.focus(); });
        </script>
        """;

    static UIElement Web(string? page = null)
    {
        web = new WebView2();
        var html = new StringBuilder("<!doctype html><title>Shop</title><style>dialog{border:1px solid}</style><h1>Big shop</h1><label>Search <input type=search id=q></label><label>Card <input type=password id=p value=hunter2></label>"
            + "<div role=switch aria-checked=true tabindex=0>Dark mode</div><button aria-haspopup=menu>More</button><button aria-pressed=true>Bold</button><textarea aria-label=Comment>hello</textarea>"
            + "<div role=dialog aria-modal=true aria-label='Confirm order' style='position:fixed;right:20px;bottom:20px;background:#fff;border:1px solid;padding:12px'><p>You will pay 120 zł.</p><button>Pay</button><button>Back</button></div>");
        for (int i = 0; i < 600; i++) html.Append($"<div><a href='#{i}'>Product {i}</a> <span>costs {i} zł</span> <button>Add {i}</button></div>");
        web.CreationProperties = new() { UserDataFolder = Path.Combine(Path.GetTempPath(), "hyperglide-test-webview") };
        web.NavigationCompleted += (_, _) => loaded = true;
        web.Loaded += async (_, _) => { await web.EnsureCoreWebView2Async();
            web.CoreWebView2.WebMessageReceived += (_, e) => Log.Add(e.TryGetWebMessageAsString());
            if (page is not null) web.CoreWebView2.DocumentTitleChanged += (_, _) => window.Title = web.CoreWebView2.DocumentTitle;
            web.NavigateToString(page ?? html.ToString());
        };
        return web;
    }
}
