using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
namespace Hyperglide.Assistant.Tools;

/// <summary>The words of a file. What it holds may be made to harm: nothing outside it is ever fetched, and everything has a limit.</summary>
internal static partial class DocumentText
{
    public const int Longest = 400_000, MostText = 4 << 20, MostEntries = 5000;
    public const long MostPacked = 60 << 20, MostXml = 40 << 20;
    static DocumentText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Read(Stream file, string ending, CancellationToken cancel)
    {
        try
        {
            var text = ending.ToLowerInvariant() switch
            {
                ".txt" or ".md" or ".csv" or ".tsv" or ".json" or ".log" => Plain(file),
                ".docx" => Office(file, cancel, Word),
                ".xlsx" => Office(file, cancel, Sheets),
                ".pptx" => Office(file, cancel, Slides),
                ".pdf" => throw new ToolException("files.read can't take text out of a PDF; open it on the screen instead, and tell the user"),
                _ => throw new ToolException("files.read knows only txt, md, csv, json, log, docx, xlsx and pptx"),
            };
            return PrivateKey().IsMatch(text) || ending.ToLowerInvariant() switch { ".json" => KeptSecret().IsMatch(text), ".csv" or ".tsv" or ".xlsx" => PasswordTable().IsMatch(text), _ => false } ? throw new ToolException(L10n.Tr("tools.no.secret")) : text;
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or NotSupportedException) { throw new ToolException("the file is damaged, protected with a password, or too large inside"); }
    }
    [GeneratedRegex("-----BEGIN [A-Z ]*PRIVATE KEY")] private static partial Regex PrivateKey();
    [GeneratedRegex(@"""(password|client_?secret|refresh_?token|access_?token|api_?key)""\s*:\s*""[^""]{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex KeptSecret();
    /// <summary>What browsers and password managers export, whatever the file is called: a column of passwords beside one of names or addresses.</summary>
    [GeneratedRegex("""^(?=(.*[,;\t])?[ "]*(login_)?(password|has[lł]o)[ "]*([,;\t\r]|$))(?=(.*[,;\t])?[ "]*(login_)?(url|uri|website|username|user|login|e-?mail|strona|u[zż]ytkownik)[ "]*([,;\t\r]|$))""", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)] private static partial Regex PasswordTable();

    private static string Plain(Stream file)
    {
        var data = new byte[(int)Math.Min(file.Length, MostText)];
        int length = file.ReadAtLeast(data, data.Length, false);
        var bytes = data.AsSpan(0, length);
        string text;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) text = Encoding.Unicode.GetString(bytes[2..]);
        else if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) text = Encoding.BigEndianUnicode.GetString(bytes[2..]);
        else
        {
            if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
            if (bytes.Contains((byte)0)) throw new ToolException("that is no text");
            // The end of what was read may be half a letter.
            int whole = bytes.Length;
            if (file.Length > MostText) while (whole > 0 && bytes.Length - whole < 4 && (bytes[whole - 1] & 0xC0) == 0x80) whole--;
            if (whole < bytes.Length && whole > 0) whole--;
            try { text = new UTF8Encoding(false, true).GetString(bytes[..whole]); }
            catch (DecoderFallbackException) { text = Encoding.GetEncoding(1250).GetString(bytes); }
        }
        return Cut(text);
    }
    private static string Cut(string text) => text.Length <= Longest ? text : text[..Longest];

    // ---- Office

    private sealed class Pack(ZipArchive zip, CancellationToken cancel)
    {
        /// <summary>What may still be unpacked: the sizes a file tells of itself may be lies.</summary>
        private long budget = MostXml;
        public readonly StringBuilder Text = new();
        public bool IsFull => Text.Length >= Longest;
        public IEnumerable<string> Names => zip.Entries.Select(e => e.FullName);
        public XmlReader? Open(string name) => zip.GetEntry(name) is { } entry
            ? XmlReader.Create(new Limited(entry.Open(), this), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true, IgnoreComments = true, IgnoreProcessingInstructions = true, MaxCharactersInDocument = MostXml }) : null;
        private void Spend(int bytes) { cancel.ThrowIfCancellationRequested(); if ((budget -= bytes) < 0) throw new InvalidDataException(); }

        private sealed class Limited(Stream inner, Pack pack) : Stream
        {
            public override int Read(byte[] buffer, int offset, int count) { int read = inner.Read(buffer, offset, count); pack.Spend(read); return read; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        }
    }

    private static string Office(Stream file, CancellationToken cancel, Action<Pack> read)
    {
        if (file.Length > MostPacked) throw new ToolException("the file is too large to read");
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
        if (zip.Entries.Count > MostEntries) throw new InvalidDataException();
        var pack = new Pack(zip, cancel);
        read(pack);
        return Cut(pack.Text.ToString().Trim());
    }

    private static void Word(Pack pack)
    {
        using var xml = pack.Open("word/document.xml") ?? throw new InvalidDataException();
        bool isText = false;
        while (!pack.IsFull && xml.Read())
            if (xml.NodeType == XmlNodeType.Element)
            {
                isText = xml.LocalName == "t" && !xml.IsEmptyElement;
                if (xml.LocalName == "tab") pack.Text.Append('\t'); else if (xml.LocalName is "br" or "cr" || xml is { LocalName: "p", IsEmptyElement: true }) pack.Text.Append('\n');
            }
            else if (xml.NodeType == XmlNodeType.EndElement) { isText = false; if (xml.LocalName is "p" or "tr") pack.Text.Append('\n'); else if (xml.LocalName == "tc") pack.Text.Append('\t'); }
            else if (isText && xml.NodeType is (XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA)) pack.Text.Append(xml.Value);
    }

    private static void Slides(Pack pack)
    {
        var slides = pack.Names.Select(n => (Name: n, Match: Slide().Match(n))).Where(s => s.Match.Success).OrderBy(s => int.Parse(s.Match.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        if (slides.Count == 0) throw new InvalidDataException();
        foreach (var (name, match) in slides)
        {
            if (pack.IsFull) return;
            pack.Text.Append("\n# Slide ").Append(match.Groups[1].Value).Append('\n');
            using var xml = pack.Open(name)!;
            while (!pack.IsFull && xml.Read())
                if (xml is { NodeType: XmlNodeType.Element, LocalName: "t" }) pack.Text.Append(Inner(xml));
                else if (xml is { NodeType: XmlNodeType.EndElement, LocalName: "p" }) pack.Text.Append('\n');
        }
    }
    [GeneratedRegex(@"^ppt/slides/slide([0-9]{1,5})\.xml$")] private static partial Regex Slide();

    private static void Sheets(Pack pack)
    {
        var shared = new List<string>();
        using (var xml = pack.Open("xl/sharedStrings.xml"))
        {
            StringBuilder? one = null;
            while (xml?.Read() == true)
                if (xml is { NodeType: XmlNodeType.Element, LocalName: "si" }) { if (xml.IsEmptyElement) shared.Add(""); else one = new(); }
                else if (xml is { NodeType: XmlNodeType.EndElement, LocalName: "si" }) { shared.Add(one?.ToString() ?? ""); one = null; }
                else if (one is not null && xml is { NodeType: XmlNodeType.Element, LocalName: "t" }) one.Append(Inner(xml));
        }
        var files = new Dictionary<string, string>();
        using (var xml = pack.Open("xl/_rels/workbook.xml.rels"))
            while (xml?.Read() == true)
                if (xml is { NodeType: XmlNodeType.Element, LocalName: "Relationship" } && xml.GetAttribute("Id") is { } id && xml.GetAttribute("Target") is { } target) files[id] = target.StartsWith('/') ? target[1..] : "xl/" + target;
        var sheets = new List<(string Name, string File)>();
        using (var xml = pack.Open("xl/workbook.xml") ?? throw new InvalidDataException())
            while (xml.Read())
                if (xml is { NodeType: XmlNodeType.Element, LocalName: "sheet" } && xml.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships") is { } id && files.TryGetValue(id, out var at)) sheets.Add((xml.GetAttribute("name") ?? "", at));
        foreach (var (name, at) in sheets)
        {
            if (pack.IsFull) return;
            pack.Text.Append("\n# Sheet ").Append(name).Append('\n');
            using var xml = pack.Open(at);
            string? type = null;
            int column = 0;
            while (!pack.IsFull && xml?.Read() == true)
            {
                if (xml is { NodeType: XmlNodeType.EndElement, LocalName: "row" }) { pack.Text.Append('\n'); column = 0; }
                else if (xml is { NodeType: XmlNodeType.Element, LocalName: "c" })
                {
                    type = xml.GetAttribute("t");
                    // Empty cells aren't written: without their place the columns would shift.
                    int place = Column(xml.GetAttribute("r"));
                    for (; column < place && place < 500; column++) pack.Text.Append('\t');
                }
                else if (xml is { NodeType: XmlNodeType.Element, LocalName: "v" or "t" })
                {
                    var value = Inner(xml);
                    pack.Text.Append(type == "s" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < shared.Count ? shared[n] : value);
                }
            }
        }
    }
    /// <summary>"C7" is 2.</summary>
    private static int Column(string? cell)
    {
        int at = 0;
        foreach (char c in cell ?? "") { if (c is < 'A' or > 'Z' || at > 20_000) break; at = at * 26 + c - 'A' + 1; }
        return Math.Max(0, at - 1);
    }

    /// <summary>The text up to the end of this element; the reader stands on the end then.</summary>
    private static string Inner(XmlReader xml)
    {
        if (xml.IsEmptyElement) return "";
        var text = new StringBuilder();
        int depth = xml.Depth;
        while (xml.Read() && xml.Depth > depth) if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace) text.Append(xml.Value);
        return text.ToString();
    }
}
