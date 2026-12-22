using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
namespace Hyperglide;

public enum InterfaceLanguage { System, Polish, English }

/// <summary>Localized text. Base table: Strings/base.{en,pl}.json, converted from upstream with .NET placeholders ({0}).
/// Each project adds or OVERRIDES keys (Windows wording!) with its own Strings/&lt;name&gt;.en.json and .pl.json, embedded
/// automatically by the csproj; call L10n.Register(typeof(X).Assembly) once (a static constructor or module
/// initializer). Later registrations win. "pl" and "en" must have the same keys.</summary>
public static class L10n
{
    private static readonly Lock Gate = new();
    private static readonly HashSet<Assembly> Seen = [];
    private static readonly ConcurrentDictionary<string, string> En = new(), Pl = new();
    private static volatile string language = Resolve(InterfaceLanguage.System);

    static L10n() => Register(typeof(L10n).Assembly);

    public static InterfaceLanguage Selection { get; private set; }
    /// <summary>"pl" or "en".</summary>
    public static string Language => language;
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(language == "pl" ? "pl-PL" : "en-US");
    public static event Action? Changed;

    public static string Resolve(InterfaceLanguage selection) => selection switch
    {
        InterfaceLanguage.Polish => "pl",
        InterfaceLanguage.English => "en",
        _ => CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pl" || CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? "pl" : "en",
    };

    public static void SetSelection(InterfaceLanguage selection)
    {
        Selection = selection;
        language = Resolve(selection);
        LocalizedStrings.Shared.Refresh();
        Changed?.Invoke();
    }

    public static void Register(Assembly assembly)
    {
        lock (Gate)
        {
            if (!Seen.Add(assembly)) return;
            foreach (var name in assembly.GetManifestResourceNames().Order())
            {
                var table = name.EndsWith(".en.json") ? En : name.EndsWith(".pl.json") ? Pl : null;
                if (table is null || !name.Contains(".Strings.")) continue;
                using var stream = assembly.GetManifestResourceStream(name)!;
                foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!) table[k] = v;
            }
        }
    }

    public static IReadOnlyDictionary<string, string> Table(string lang) => lang == "pl" ? Pl : En;

    /// <summary>Falls back to English, then to the key.</summary>
    public static string Tr(string key, string? lang = null) =>
        ((lang ?? language) == "pl" && Pl.TryGetValue(key, out var p)) ? p : En.TryGetValue(key, out var e) ? e : key;

    public static string Format(string key, params object?[] args) => string.Format(Culture, Tr(key), args);
    public static string FormatIn(string lang, string key, params object?[] args) =>
        string.Format(CultureInfo.GetCultureInfo(lang == "pl" ? "pl-PL" : "en-US"), Tr(key, lang), args);
}

/// <summary>XAML: Text="{Binding [some.key], Source={x:Static hg:LocalizedStrings.Shared}}" updates live on a language change.</summary>
public sealed class LocalizedStrings : INotifyPropertyChanged
{
    public static LocalizedStrings Shared { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public string this[string key] => L10n.Tr(key);
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}
