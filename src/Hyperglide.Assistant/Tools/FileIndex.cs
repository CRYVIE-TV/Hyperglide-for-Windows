using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;
namespace Hyperglide.Assistant.Tools;

/// <summary>Windows Search. It knows only the folders it was told to look at, and what it says is checked by whoever asks.</summary>
internal static class FileIndex
{
    public const int Most = 400;

    /// <summary>Paths, the newest first. Null: the index doesn't answer.</summary>
    public static List<string>? Find(FileSearch search, IReadOnlyList<string> folders, CancellationToken cancel)
    {
        dynamic? connection = null, records = null;
        try
        {
            connection = Make("ADODB.Connection");
            connection.ConnectionTimeout = 5; connection.CommandTimeout = 8;
            connection.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            records = Make("ADODB.Recordset");
            records.Open(Query(search, folders), connection);
            var found = new List<string>();
            while (!(bool)records.EOF && found.Count < Most)
            {
                cancel.ThrowIfCancellationRequested();
                // Not the path for display: that one is translated.
                if (records.Fields.Item(0).Value is string url && url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) found.Add(url[5..].TrimStart('/').Replace('/', '\\'));
                records.MoveNext();
            }
            return found;
        }
        catch (Exception e) when (e is COMException or RuntimeBinderException or InvalidCastException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { return null; }
        finally { if (records is not null) Marshal.FinalReleaseComObject((object)records); if (connection is not null) Marshal.FinalReleaseComObject((object)connection); }
    }
    private static dynamic Make(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name) ?? throw new NotSupportedException(name))!;

    internal static string Query(FileSearch s, IReadOnlyList<string> folders)
    {
        static string Text(string text) => text.Replace("'", "''");
        // % _ and [ mean something in LIKE; any letter there is near enough, for the names are looked at again.
        static string Like(string word) => Text(string.Concat(word.Select(c => c is '%' or '[' or ']' ? '_' : c)));
        static string Day(DateTime at) => at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        List<string> all = [$"({string.Join(" OR ", folders.Select(f => $"SCOPE='file:{Text(f.Replace('\\', '/'))}'"))})", "System.ItemType <> 'Directory'"];
        all.AddRange(s.Words.Select(w => $"System.FileName LIKE '%{Like(w)}%'"));
        if (s.Endings.Count > 0) all.Add($"({string.Join(" OR ", s.Endings.Select(e => $"System.FileExtension = '{Text(e)}'"))})");
        if (s.Smallest is { } least) all.Add(string.Create(CultureInfo.InvariantCulture, $"System.Size >= {least}"));
        if (s.Largest is { } most) all.Add(string.Create(CultureInfo.InvariantCulture, $"System.Size <= {most}"));
        if (s.After is { } after) all.Add($"System.DateModified >= '{Day(after)}'");
        if (s.Before is { } before) all.Add($"System.DateModified <= '{Day(before)}'");
        return $"SELECT TOP {Most} System.ItemUrl FROM SystemIndex WHERE {string.Join(" AND ", all)} ORDER BY System.DateModified DESC";
    }
}
