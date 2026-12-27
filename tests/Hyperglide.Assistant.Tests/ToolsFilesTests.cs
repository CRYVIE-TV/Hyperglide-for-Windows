using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Tools;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class ToolsFilesTests : IDisposable
{
    private readonly ToolsRig rig = new();
    public ToolsFilesTests() => rig.Switch("change");
    public void Dispose() => rig.Dispose();
    private static bool Is(string path, string text = "text") => File.Exists(path) && File.ReadAllText(path) == text;

    [Fact] public async Task FindsByNameKindAgeAndSizeAndNothingHidden()
    {
        rig.File("Żółta faktura.pdf"); rig.File(@"deep\faktura stara.pdf"); rig.File("faktura.txt", new string('x', 5000)); rig.File(@".git\faktura.pdf");
        File.SetLastWriteTime(rig.At(@"deep\faktura stara.pdf"), rig.Host.Now.LocalDateTime.AddDays(-400)); File.SetLastWriteTime(rig.At("Żółta faktura.pdf"), rig.Host.Now.LocalDateTime.AddDays(-2));
        File.SetAttributes(rig.File("faktura ukryta.pdf"), FileAttributes.Hidden);
        var found = await rig.Use("files.find", "FAKTURA zolta");
        Assert.Contains("Żółta faktura.pdf", found); Assert.StartsWith("1 files", found);
        Assert.StartsWith("2 files", await rig.Use("files.find", "faktura", "kind=pdf"));
        Assert.Contains("stara", await rig.Use("files.find", "kind=document", "older=365"));
        Assert.DoesNotContain("stara", await rig.Use("files.find", "kind=pdf", "newer=30"));
        Assert.Contains("faktura.txt", await rig.Use("files.find", "min=4KB"));
        Assert.StartsWith("1 files", await rig.Use("files.find", "faktura", rig.At("deep")));
        Assert.Contains("[deep]", await rig.Use("files.list", rig.Downloads));
        await rig.Refused("files.find"); await rig.Refused("files.find", "kind=???"); await rig.Refused("files.find", "x", "min=lots");
    }
    [Fact] public void TheIndexIsAskedWithHarmlessWords()
    {
        var query = FileIndex.Query(new(["o'neil%"], [".pdf"], 5, null, null, null), [@"C:\Users\o'me"]);
        Assert.Contains("LIKE '%o''neil_%'", query); Assert.Contains("SCOPE='file:C:/Users/o''me'", query); Assert.Contains("System.Size >= 5", query);
    }

    [Fact] public async Task ForbiddenPlacesAreNeitherSeenNorChanged()
    {
        var other = Path.Combine(rig.Root, "users", "other", "a.txt"); File.WriteAllText(other, "x");
        var program = Path.Combine(rig.Root, "programs", "a.txt"); File.WriteAllText(program, "x");
        var mine = rig.File("mine.txt");
        Directory.CreateDirectory(rig.At("hidden")).Attributes |= FileAttributes.Hidden;
        var hidden = rig.File(@"hidden\a.txt");
        foreach (var path in new[] { other, program, hidden, @"\\server\share\a.txt", @"\\?\C:\a.txt", "a.txt", mine + ":stream", mine + "::$DATA", @"C:\Windows\win.ini", rig.At("none.txt") })
        {
            await rig.Refused("files.read", path); await rig.Refused("files.move", path, rig.At("x.txt")); await rig.Refused("files.copy", path, rig.At("x.txt"));
        }
        foreach (var to in new[] { Path.GetDirectoryName(other)!, Path.GetDirectoryName(program)!, rig.At("hidden"), rig.At(@"..\..\other\b.txt"), rig.At(@".ssh\b.txt"), rig.At("CON.txt"), rig.At("b.txt:s"), rig.At("b\u202Etxt.exe"), @"\\server\share\" })
            await rig.Refused("files.move", mine, to);
        Assert.True(Is(mine)); Assert.Empty(rig.Asked);
    }
    [Fact] public async Task ALinkLeadsNowhereElse()
    {
        var secret = Path.Combine(rig.Root, "users", "other", "a.txt"); File.WriteAllText(secret, "x");
        // A junction needs no rights.
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{rig.At("link")}\" \"{Path.GetDirectoryName(secret)}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!) p.WaitForExit();
        Assert.True(Directory.Exists(rig.At("link")));
        await rig.Refused("files.read", rig.At(@"link\a.txt")); await rig.Refused("files.list", rig.At("link")); await rig.Refused("files.move", rig.File("m.txt"), rig.At("link"));
        Assert.Contains("no such file", await rig.Use("files.find", "a.txt", "kind=txt"));
        Directory.Delete(rig.At("link"));
    }

    [Theory, InlineData(".env"), InlineData("prod.env"), InlineData("vault.kdbx"), InlineData("id_rsa"), InlineData("id_ed25519.txt"), InlineData("cookies.txt"), InlineData("Hasła.txt"), InlineData("moje hasla 2.docx"), InlineData("passwords.csv"),
     InlineData("server.pem"), InlineData("client_secret_123.json"), InlineData("logins.json"), InlineData("kody zapasowe.txt"), InlineData("recovery-codes.txt"), InlineData("api_key.txt"),
     InlineData("myPasswords.txt"), InlineData("1PasswordExport-2026.csv"), InlineData("bitwarden_export_2026.json"), InlineData("logins.csv")]
    public async Task FilesWithKeysAreNeverReadNorGivenAnotherName(string name)
    {
        var path = rig.File(name, "the secret");
        Assert.True(FileNames.IsSecret(name));
        Assert.DoesNotContain("the secret", (await rig.Refused("files.read", path)).Message);
        await rig.Refused("files.rename", path, "a.txt"); await rig.Refused("files.copy", path, rig.At("a.txt")); await rig.Refused("files.move", path, rig.At("a.txt"));
    }
    [Theory, InlineData("invoice.txt"), InlineData("environment.md"), InlineData("monkey.txt"), InlineData("Umowa.docx"), InlineData("zahaslony.txt")]
    public void OrdinaryNamesAreNoSecrets(string name) => Assert.False(FileNames.IsSecret(name));
    [Fact] public async Task APrivateKeyInAnOrdinaryFileIsNotRead() => await rig.Refused("files.read", rig.File("notes.txt", "x\n-----BEGIN OPENSSH PRIVATE KEY-----\nabc"));

    [Theory, InlineData("export.csv", "url,username,password\r\nhttps://a.example,me,the secret", true), InlineData("export.csv", "\"Title\";\"Login\";\"Hasło\"\nBank;me;the secret", true), InlineData("app.json", "{\"db\": {\"Password\" : \"the secret\"}}", true),
     InlineData("rules.csv", "topic,text\nlogin,the password must be long", false), InlineData("app.json", "{\"password\": \"\", \"theme\": \"dark\"}", false)]
    public async Task ExportedPasswordsAreNotReadWhateverTheFileIsCalled(string name, string text, bool isSecret)
    {
        if (isSecret) Assert.DoesNotContain("the secret", (await rig.Refused("files.read", rig.File(name, text))).Message); else Assert.EndsWith(text, await rig.Use("files.read", rig.File(name, text)));
    }

    // ---- Reading documents

    private string Zip(string name, params (string Name, string Text)[] parts)
    {
        var path = rig.At(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in parts) { using var w = new StreamWriter(zip.CreateEntry(entry).Open()); w.Write(text); }
        return path;
    }
    [Fact] public async Task ReadsTextInPartsAndInOldEncodings()
    {
        Assert.EndsWith("zażółć", await rig.Use("files.read", rig.File("a.txt", "zażółć")));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllBytes(rig.At("b.csv"), Encoding.GetEncoding(1250).GetBytes("zażółć"));
        Assert.EndsWith("zażółć", await rig.Use("files.read", rig.At("b.csv")));
        var big = rig.File("c.log", new string('a', ToolsFeature.PartLength) + "tail");
        Assert.StartsWith("part 1 of 2", await rig.Use("files.read", big)); Assert.EndsWith("\ntail", await rig.Use("files.read", big, "2"));
        await rig.Refused("files.read", big, "3");
        Assert.Contains("PDF", (await rig.Refused("files.read", rig.File("d.pdf"))).Message);
        await rig.Refused("files.read", rig.File("e.exe")); await rig.Refused("files.read", rig.File("f.txt", "a\0b"));
        Assert.All(rig.Host.Logged, l => Assert.Equal((LogKind.Tool, L10n.Tr("tools.log.read")), l));
    }
    [Fact] public async Task ReadsWordExcelAndPowerPoint()
    {
        const string w = "xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'", s = "xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'", r = "xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'";
        var word = Zip("a.docx", ("word/document.xml", $"<w:document {w}><w:body><w:p><w:r><w:t>Good</w:t><w:tab/><w:t xml:space='preserve"
            + "'> day</w:t></w:r></w:p><w:p><w:r><w:t>Second</w:t></w:r></w:p></w:body></w:document>"));
        Assert.EndsWith("Good\t day\nSecond", await rig.Use("files.read", word));
        var sheet = Zip("a.xlsx", ("xl/workbook.xml", $"<workbook {s} {r}><sheets><sheet name='Costs' sheetId='1' r:id='r1'/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships><Relationship Id='r1' Target='worksheets/sheet1.xml'/></Relationships>"), ("xl/sharedStrings.xml", $"<sst {s}><si><t>Rent</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet {s}><sheetData><row><c r='A1' t='s'><v>0</v></c><c r='C1'><v>12.5</v></c></row><row><c r='B2' t='inlineStr'><is><t>x</t></is></c></row></sheetData></worksheet>"));
        Assert.EndsWith("# Sheet Costs\nRent\t\t12.5\n\tx", await rig.Use("files.read", sheet));
        const string a = "<p:sld xmlns:p='p' xmlns:a='a'><a:p><a:t>{0}</a:t></a:p></p:sld>";
        var slides = Zip("a.pptx", ("ppt/slides/slide10.xml", string.Format(a, "last")), ("ppt/slides/slide2.xml", string.Format(a, "first")));
        var text = await rig.Use("files.read", slides);
        Assert.True(text.IndexOf("first") > 0 && text.IndexOf("first") < text.IndexOf("last"));
    }
    [Fact] public async Task ATrapInADocumentIsRefused()
    {
        await rig.Refused("files.read", Zip("dtd.docx", ("word/document.xml", "<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///C:/Windows/win.ini'>]><x>&e;</x>")));
        await rig.Refused("files.read", Zip("bomb.docx", ("word/document.xml", "<x>" + new string(' ', (int)DocumentText.MostXml + 10) + "</x>")));
        await rig.Refused("files.read", rig.File("broken.docx", "no zip"));
    }

    // ---- Changing

    [Fact] public async Task OneSmallChangeNeedsNoQuestionAndIsTakenBack()
    {
        var a = rig.File("a.txt");
        await rig.Use("files.move", a, rig.At("Papers"));
        Assert.True(Is(rig.At(@"Papers\a.txt"))); Assert.False(File.Exists(a)); Assert.Empty(rig.Asked);
        await rig.Use("files.undo");
        Assert.True(Is(a)); Assert.False(Directory.Exists(rig.At("Papers")));
        await rig.Use("files.rename", a, "B.txt"); Assert.True(Is(rig.At("B.txt")));
        await rig.Use("files.rename", rig.At("B.txt"), "b.txt"); Assert.Equal("b.txt", Path.GetFileName(Directory.GetFiles(rig.Downloads).Single()));
        Assert.All(rig.Host.Logged, l => Assert.True(l.Kind == LogKind.Tool && !l.Text.Contains(".txt")));
    }
    [Fact] public async Task ManySmallChangesInOneTaskAreAskedAbout()
    {
        for (int i = 0; i < ToolsFeature.MostUnasked; i++) await rig.Use("files.newfolder", rig.At("f" + i));
        Assert.Empty(rig.Asked);
        await rig.Use("files.newfolder", rig.At("more")); Assert.Contains("more", Assert.Single(rig.Asked));
        rig.It.TaskBegan("next"); await rig.Use("files.newfolder", rig.At("other")); Assert.Single(rig.Asked);
    }
    [Fact] public async Task ANewEndingIsAskedAbout() { await rig.Use("files.rename", rig.File("a.txt"), "a.bat"); Assert.Contains("a.bat", Assert.Single(rig.Asked)); }

    // Words planted in a file must not get this done without the user seeing it.
    [Fact] public async Task WhatCouldDoHarmIsAskedAboutAlsoWhenItIsOneFile()
    {
        async Task Asks(string tool, params string[] a) { rig.It.TaskBegan("next"); int before = rig.Asked.Count; await rig.Use(tool, a); Assert.Equal(before + 1, rig.Asked.Count); }
        await Asks("files.rename", rig.File("setup.exe"), "Invoice.pdf.exe");
        await Asks("files.move", rig.File("version.dll"), rig.At("Tool"));
        await Asks("files.copy", rig.File("tax.txt"), rig.Documents + "\\");
        ToolsRig.MarkAsSynced(Directory.CreateDirectory(rig.At("Shared")).FullName);
        await Asks("files.move", rig.At("tax.txt"), rig.At("Shared")); Assert.True(Is(rig.At(@"Shared\tax.txt")));
        rig.It.TaskBegan("next"); int asked = rig.Asked.Count; await rig.Use("files.rename", rig.At(@"Shared\tax.txt"), "tax 2026.txt"); Assert.Equal(asked, rig.Asked.Count);
        await rig.Refused("files.newfolder", rig.At("x.{645FF040-5081-101B-9F08-00AA002F954E}"));
    }
    [Fact] public async Task ANewEndingIsNeverHiddenInALongList()
    {
        List<string> pairs = [];
        for (int i = 0; i < 20; i++) pairs.AddRange([rig.File($"p{i}.txt"), rig.At("Papers") + "\\"]);
        pairs.AddRange([rig.File("last.txt"), rig.At(@"Papers\last.bat")]);
        await rig.Use("files.move", [.. pairs]); Assert.Contains("last.bat", Assert.Single(rig.Asked));
        for (int i = 0; i < 13; i++) rig.File($"q{i}.txt");
        await rig.Refused("files.move", [.. Enumerable.Range(0, 13).SelectMany(i => new[] { rig.At($"q{i}.txt"), rig.At($@"Papers\q{i}.bat") })]);
    }

    [Fact] public async Task NothingIsEverReplaced()
    {
        var a = rig.File("a.txt", "new"); rig.File(@"Papers\a.txt", "old");
        await rig.Use("files.move", a, rig.At("Papers"));
        Assert.True(Is(rig.At(@"Papers\a.txt"), "old")); Assert.True(Is(rig.At(@"Papers\a (2).txt"), "new"));
        await rig.Refused("files.rename", rig.At(@"Papers\a (2).txt"), "a.txt");
        // Its old place is taken by then: it stays, and the way back stays too.
        rig.File("a.txt", "third");
        await rig.Refused("files.undo");
        Assert.True(Is(a, "third")); Assert.True(Is(rig.At(@"Papers\a (2).txt"), "new"));
        File.Delete(a); await rig.Use("files.undo"); Assert.True(Is(a, "new"));
    }
    [Fact] public async Task ANameTakenDuringTheQuestionStopsThePlan()
    {
        var (a, b) = (rig.File("a.txt"), rig.File("b.txt"));
        rig.OnAsk = () => rig.File(@"Papers\b.txt", "foreign");
        Assert.Contains("1 of 2", (await rig.Refused("files.move", a, rig.At("Papers"), b, rig.At("Papers"))).Message);
        Assert.True(Is(rig.At(@"Papers\b.txt"), "foreign")); Assert.True(Is(b)); Assert.True(Is(rig.At(@"Papers\a.txt")));
        await rig.Use("files.undo"); Assert.True(Is(a)); Assert.True(Is(rig.At(@"Papers\b.txt"), "foreign"));
    }
    [Fact] public async Task AFileSwappedDuringTheQuestionIsNotMoved()
    {
        var (a, b) = (rig.File("a.txt"), rig.File("b.txt"));
        rig.OnAsk = () => { File.Move(a, rig.At("kept.txt")); File.WriteAllText(a, "another"); };
        await rig.Refused("files.move", a, rig.At("Papers"), b, rig.At("Papers"));
        Assert.True(Is(a, "another")); Assert.True(Is(b)); Assert.Empty(Directory.GetFiles(rig.At("Papers")));
    }

    [Fact] public async Task TidyingIsOneQuestionAndOneWayBack()
    {
        for (int i = 0; i < 20; i++) rig.File($"p{i}.jpg");
        rig.File("doc.pdf"); rig.File("invoice 1.xyz"); rig.File("rest.bin"); rig.File("half.jpg.crdownload"); rig.File("passwords.pdf"); rig.File(@"sub\deep.jpg");
        rig.OnAsk = () => { var list = (FeatureRow.Info)rig.Row("waiting"); for (int i = 0; i < 20; i++) Assert.Contains($"p{i}.jpg", list.Detail); };
        await rig.Use("files.tidy", rig.Downloads, "Pictures=image", "Papers=pdf;invoice*.*");
        var question = Assert.Single(rig.Asked);
        Assert.Contains("22", question); Assert.Contains(L10n.Format("tools.ask.count", 20, rig.At("Pictures")), question); Assert.Contains(L10n.Format("tools.ask.folder", rig.At("Papers")), question);
        Assert.DoesNotContain(rig.It.Card!.Rows, r => r.Id == "waiting");
        Assert.Equal(20, Directory.GetFiles(rig.At("Pictures")).Length); Assert.Equal(2, Directory.GetFiles(rig.At("Papers")).Length);
        foreach (var stays in new[] { "rest.bin", "half.jpg.crdownload", "passwords.pdf", @"sub\deep.jpg" }) Assert.True(Is(rig.At(stays)));
        rig.OnAsk = null; await rig.Use("files.undo");
        Assert.Equal(2, rig.Asked.Count); Assert.False(Directory.Exists(rig.At("Pictures"))); Assert.Equal(25, Directory.GetFiles(rig.Downloads).Length);
    }
    [Fact] public async Task ANoAndAFullStopMoveNothing()
    {
        string[] pairs = [rig.File("a.txt"), rig.At("Papers"), rig.File("b.txt"), rig.At("Papers")];
        rig.Yes = false; await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Use("files.move", pairs));
        rig.Yes = true; rig.OnAsk = rig.Host.Halt; await Assert.ThrowsAnyAsync<Exception>(() => rig.Use("files.move", pairs));
        Assert.False(Directory.Exists(rig.At("Papers"))); Assert.DoesNotContain(rig.It.Card!.Rows, r => r is FeatureRow.Entry e && e.Id.StartsWith("undo."));
    }
    [Fact] public async Task WithoutTheUserOrInACallNothingIsChangedOrTold()
    {
        var a = rig.File("a.txt");
        await Assert.ThrowsAsync<ToolException>(() => rig.Host.Tools.ReadAsync("files.move", [a, rig.At("x")], default));
        rig.Host.IsOnCall = true;
        await rig.Refused("files.move", a, rig.At("x")); await rig.Refused("files.read", a); await rig.Refused("files.list", rig.Downloads); await rig.Refused("files.find", "a");
    }

    [Fact] public async Task ACopyKeepsTheMarkOfTheInternetAndGoesBackOnlyUntouched()
    {
        var a = rig.File("a.txt"); File.WriteAllText(a + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
        await rig.Use("files.copy", a, rig.At("copy.txt"));
        Assert.True(Is(a)); Assert.Contains("ZoneId=3", File.ReadAllText(rig.At("copy.txt") + ":Zone.Identifier"));
        File.WriteAllText(rig.At("copy.txt"), "worked on");
        await rig.Refused("files.undo"); Assert.Single(rig.Asked); Assert.True(Is(rig.At("copy.txt"), "worked on"));
    }
    /// <summary>The real Windows, with a word before each look at a file.</summary>
    public class WatchedPc : System.Reflection.DispatchProxy
    {
        internal PcCare Pc = new(); internal Action<string>? OnLook;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? a) { if (method!.Name == nameof(IPcCare.LookAt)) OnLook?.Invoke((string)a![0]!); return method.Invoke(Pc, a); }
    }
    [Fact] public async Task ACrashAmongCopiesLosesNoneOfThemAndGuessesAtNone()
    {
        var (a, b) = (rig.File("a.txt"), rig.File("b.txt"));
        var kept = Path.Combine(rig.Host.Folder, "Memory", "assistant-tools.bin"); byte[]? atCrash = null;
        var pc = System.Reflection.DispatchProxy.Create<IPcCare, WatchedPc>();
        using var it = new ToolsFeature(rig.Host, new FileDesk(pc, rig.Places), new ConnectionCaller(rig.Web)); rig.Host.OwnTools = [.. it.Tools];
        rig.OnAsk = () => ((WatchedPc)(object)pc).OnLook = path => { if (path == b) atCrash ??= File.ReadAllBytes(kept); };
        await rig.Use("files.copy", a, rig.At("c.txt"), b, rig.At("d.txt"));
        File.WriteAllBytes(kept, atCrash!);
        var store = rig.Host.Store<ToolsData>("tools"); var steps = store.Value.Operations.Single().Steps;
        Assert.Equal((new PcCare().LookAt(rig.At("c.txt"))!.Id, ""), (steps[0].Id, steps[1].Id));
        // The second one was made, but nothing tells so any more: it stays, and nobody says that all is as before.
        steps.RemoveAt(0); store.Save();
        using var again = rig.Make();
        ((FeatureRow.Entry)again.Card!.Rows.First(r => r.Id.StartsWith("undo."))).Buttons[0].Press(); await again.Undoing;
        Assert.True(rig.Host.Told.Single().Failed); Assert.True(Is(rig.At("d.txt")));
    }
    /// <summary>Leaves one tiny file in the Recycle Bin.</summary>
    [Fact, Trait("Category", "Desktop")] public async Task InTheRealDocumentsAnUntouchedCopyGoesToTheRealBin()
    {
        var root = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Hyperglide test " + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using var it = new ToolsFeature(rig.Host, new FileDesk(new PcCare()), new ConnectionCaller(rig.Web)); rig.Host.OwnTools = [.. it.Tools];
            var (a, copy) = (Path.Combine(root, "a ąę.txt"), Path.Combine(root, "copy.txt")); File.WriteAllText(a, "made by a test of Hyperglide");
            await rig.Use("files.copy", a, copy); Assert.Empty(rig.Asked); Assert.True(File.Exists(copy));
            await rig.Use("files.undo"); Assert.Contains(L10n.Tr("tools.ask.undo.copy").Split('\n')[0], Assert.Single(rig.Asked)); Assert.False(File.Exists(copy)); Assert.True(File.Exists(a));
            await rig.Use("files.tidy", root, "Papers=document"); Assert.True(File.Exists(Path.Combine(root, "Papers", "a ąę.txt")));
            await rig.Use("files.undo"); Assert.True(File.Exists(a)); Assert.False(Directory.Exists(Path.Combine(root, "Papers")));
            await rig.Refused("files.undo");
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact] public async Task AFolderThatIsInUseByThenStaysAndThatIsSaid()
    {
        await rig.Use("files.newfolder", rig.At("New")); rig.File(@"New\mine.txt");
        Assert.Equal(L10n.Format("tools.fail.folder", rig.At("New")), (await rig.Refused("files.undo")).Message);
        Assert.True(Is(rig.At(@"New\mine.txt"))); Assert.DoesNotContain(L10n.Format("tools.log.undone", 0), rig.Host.Logged.Select(l => l.Text));
    }
    [Fact] public async Task TheWayBackOutlivesTheProgramAndTheSwitch()
    {
        var a = rig.File("a.txt"); await rig.Use("files.move", a, rig.At("Papers")); rig.Switch("change", false);
        Assert.False(rig.It.Take("cofnij przeniesienie plików", InputSource.Typed));
        using var again = rig.Make();
        ((FeatureRow.Entry)again.Card!.Rows.First(r => r.Id.StartsWith("undo."))).Buttons[0].Press(); await again.Undoing;
        Assert.True(Is(a)); Assert.Null(rig.Host.Told.Single().Aloud);
    }
    [Theory, InlineData("Jarvis, cofnij przeniesienie plików.", true), InlineData("undo the file move", true), InlineData("cofnij", false), InlineData("cofnij przeniesienie plików i zamknij okno", false)]
    public async Task OnlyClearWordsTakeAMoveBack(string words, bool isTaken)
    {
        Assert.False(rig.It.Take(words, InputSource.Typed)); // Nothing to take back yet.
        var a = rig.File("a.txt"); await rig.Use("files.move", a, rig.At("Papers"));
        rig.Host.IsBusy = true; Assert.False(rig.It.Take(words, InputSource.Typed)); rig.Host.IsBusy = false;
        Assert.Equal(isTaken, rig.It.Take(words, InputSource.Typed)); await rig.It.Undoing;
        Assert.Equal(isTaken, Is(a));
        if (isTaken) Assert.True(rig.Host.Told.Single().Aloud!.All(char.IsAscii));
    }

    [Fact] public async Task SearchesAtTheSameTimeWaitForEachOther()
    {
        for (var i = 0; i < 40; i++) rig.File($"faktura {i}.txt");
        // Refusing the second one would fail a job in the background only because another one is searching.
        var found = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => rig.Use("files.find", "faktura", "walk")));
        Assert.All(found, f => Assert.Contains("faktura", f));
    }
}
