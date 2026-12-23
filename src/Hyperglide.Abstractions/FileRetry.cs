namespace Hyperglide;

/// <summary>File steps that an antivirus, the search indexer or a backup may block for a moment, right after a file was written.</summary>
public static class FileRetry
{
    /// <summary>Tries for about half a second, then throws what the last try threw.</summary>
    public static T Run<T>(Func<T> step)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return step(); }
            catch (Exception e) when (attempt < 20 && e is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(25); }
        }
    }
    public static void Run(Action step) => Run(() => { step(); return true; });

    /// <summary>Puts a finished draft in place of a file, in one step.</summary>
    public static void Replace(string draft, string file) => Run(() => File.Move(draft, file, true));
}
