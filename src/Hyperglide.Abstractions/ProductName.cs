namespace Hyperglide;

public static class ProductName
{
    public const string Display = "Hyperglide";
    public const string Spoken = "hyperglide";
    /// <summary>What people say and what recognition makes of it, lower case, without Polish diacritics.</summary>
    public static readonly string[] SpokenForms =
        ["hyperglide", "hyper glide", "hajperglajd", "hajper glajd", "hiperglajd", "glide", "glajd"];
    private static readonly string[][] SpokenWords = [.. SpokenForms.Select(f => f.Split(' ')).OrderByDescending(f => f.Length)];

    public static List<string> Canonicalized(IReadOnlyList<string> words)
    {
        var result = new List<string>(words.Count);
        for (int i = 0; i < words.Count;)
        {
            var form = SpokenWords.FirstOrDefault(f => i + f.Length <= words.Count && f.Select((w, k) => words[i + k] == w).All(x => x));
            result.Add(form is null ? words[i] : Spoken);
            i += form?.Length ?? 1;
        }
        return result;
    }

    /// <summary>%LOCALAPPDATA%\Hyperglide: settings.json, Notes, Models, Logs.</summary>
    public static string DataFolder { get; set; } =
        Environment.GetEnvironmentVariable("HYPERGLIDE_DATA") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hyperglide");
}
