using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tools;

/// <summary>What the name of a file says about it.</summary>
internal static partial class FileNames
{
    private static readonly Dictionary<string, string[]> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image"] = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".tif", ".tiff", ".svg"],
        ["video"] = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v"],
        ["audio"] = [".mp3", ".wav", ".flac", ".m4a", ".ogg", ".opus", ".wma"],
        ["document"] = [".pdf", ".docx", ".doc", ".odt", ".rtf", ".txt", ".md", ".xlsx", ".xls", ".ods", ".csv", ".pptx", ".ppt", ".odp", ".epub"],
        ["archive"] = [".zip", ".7z", ".rar", ".tar", ".gz", ".iso"],
        ["program"] = [".exe", ".msi", ".msix", ".appx"],
    };
    /// <summary>Known, and Windows doesn't run it.</summary>
    public static bool IsHarmless(string path) => Kinds.Any(k => k.Key != "program" && k.Value.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
    /// <summary>"image", "pdf", ".pdf" or "*.pdf". Null: that is no kind.</summary>
    public static string[]? Endings(string kind)
    {
        if (Kinds.TryGetValue(kind.EndsWith('s') ? kind[..^1] : kind, out var all)) return all;
        var end = "." + kind.TrimStart('*').TrimStart('.').ToLowerInvariant();
        return Ending().IsMatch(end) ? [end] : null;
    }
    [GeneratedRegex(@"^\.[a-z0-9_]{1,12}$")] private static partial Regex Ending();

    /// <summary>Holds keys or passwords, as far as its name tells: the model never reads it, and nobody gives it another name.</summary>
    public static bool IsSecret(string path)
    {
        var name = FlatText.Of(FlatText.Whole(Path.GetFileName(path.TrimEnd('\\', '/')))).TrimEnd('.', ' ');
        return Secret().IsMatch(name);
    }
    [GeneratedRegex("""
        ^\.                                                                   # .env, .netrc, .npmrc, .git-credentials
        | (^|[^a-z])env(\.[a-z]+)?$
        | \.(kdbx?|keyx?|pem|pfx|p12|ppk|jks|keystore|pvk|der|asc|gpg|pgp|ovpn|rdp|psafe3|1pux|agilekeychain|opvault|wallet|env)(\.(bak|old|txt|json|[0-9]+))*$
        | (^|[^a-z])id_(rsa|dsa|ecdsa|ed25519)
        | ^(key[34]\.db|login\ ?data|logins\.(json|csv)|web\ data|local\ state|wallet\.dat|signons)
        | cookies?([^a-z]|$)
        | password|passwd|passphrase                                          # also myPasswords
        | ^(bitwarden|lastpass|1password|dashlane|nordpass|keepass|proton[ _-]?pass)   # what they export
        | (^|[^a-z])(has[lł][oa]|hasel|credentials?|secrets?|private[ _-]?key|api[ _-]?keys?|client_secret\w*|access[ _-]?tokens?|tokens?)([^a-z]|$)
        | (recovery|backup|seed|zapasowe|odzyskiwania)[ _-]?(codes?|keys?|phrase|kody)
        | kody[ _-]?(zapasowe|odzyskiwania|2fa)
        | (^|[^a-z])(2fa|bitlocker)([^a-z]|$)
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)] private static partial Regex Secret();

    /// <summary>A name Windows takes and shows as it is; "x.{number}" it would show as something of its own.</summary>
    public static bool IsGood(string name) => name.Length is > 0 and < 200 && name[0] is not ('.' or ' ') && name[^1] is not ('.' or ' ') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains(".{")
        && Care.CareText.Plain(name) == name && !Reserved().IsMatch(name);
    [GeneratedRegex(@"^(con|prn|aux|nul|conin\$|conout\$|(com|lpt)[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Reserved();

    /// <summary>Still being written by a browser.</summary>
    public static bool IsUnfinished(string name) => Path.GetExtension(name).ToLowerInvariant() is ".crdownload" or ".part" or ".partial" or ".download" or ".tmp" or ".opdownload";
}
