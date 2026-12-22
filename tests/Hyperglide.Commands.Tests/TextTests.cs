using System.Text.Json;
using System.Text.RegularExpressions;
namespace Hyperglide.Commands.Tests;

public class TextTests
{
    private static Dictionary<string, string> Load(string language)
    {
        using var stream = typeof(LocalCommands).Assembly.GetManifestResourceNames().Where(n => n.EndsWith($"commands.{language}.json")).Select(n => typeof(LocalCommands).Assembly.GetManifestResourceStream(n)!).Single();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    [Fact] public void Both_languages_have_the_same_keys_and_placeholders()
    {
        Dictionary<string, string> en = Load("en"), pl = Load("pl");
        Assert.Equal(en.Keys.Order(), pl.Keys.Order());
        foreach (var (key, text) in en)
        {
            static string Holes(string t) => string.Join(',', Regex.Matches(t, @"\{\d\}").Select(m => m.Value).Distinct().Order());
            Assert.Equal((key, Holes(text)), (key, Holes(pl[key])));
        }
    }

    [Theory, InlineData(InterfaceLanguage.English), InlineData(InterfaceLanguage.Polish)]
    public void Nothing_shown_here_speaks_of_a_Mac(InterfaceLanguage language)
    {
        L10n.SetSelection(language);
        try
        {
            var texts = CommandCatalog.Groups.SelectMany(g => g.Entries.Select(e => e.Detail).Append(g.Title))
                .Concat(Enum.GetValues<NoteError>().Select(k => new NoteException(k).Message)).Concat(Enum.GetValues<FieldPasteError>().Select(k => new FieldPasteException(k, "x").Message))
                .Concat(Enum.GetValues<T3Error>().Select(k => new T3Exception(k, "a", "b").Message)).Concat(Enum.GetValues<ObsError>().Select(k => new ObsException(k, "a", "b").Message))
                .Concat(Load("en").Keys.Select(k => L10n.Tr(k))).Concat(new[] { "local_cmd.msg.help", "notes.transfer_help", "shelf.interpret.notice", "shelf.interpret.failed", "t3.msg.draft_ready" }.Select(k => L10n.Tr(k)));
            foreach (var t in texts) Assert.False(Regex.IsMatch(t, @"\bMac|macOS|⌘|⌥|Finder|Apple|Screen Studio|Beta|\bGlide\b"), t);
        }
        finally { L10n.SetSelection(InterfaceLanguage.System); }
    }

    [Fact] public void Commands_naming_the_app_work_under_every_name()
    {
        foreach (var name in new[] { "Hyperglide", "hyper glide", "Hajperglajd", "Glide" }) Dsl.Equal(LocalCommand.Recognize($"Otwórz ustawienia {name}"), new LocalCommand.Settings(), name);
        Assert.Null(LocalCommand.Recognize("Jak działa Hyperglide?"));
    }
}
