using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Hyperglide.Commands;

/// <summary>One entry of the Shelf. Stored as note.json in the same form as on the Mac: dates are seconds since 2001, ids upper case.</summary>
public sealed record ClipNote
{
    [JsonRequired] public Guid Id { get; init; } = Guid.NewGuid();
    [JsonRequired] public DateTimeOffset Created { get; init; } = Rounded(DateTimeOffset.UtcNow);
    [JsonRequired] public NoteKind Kind { get; init; }
    /// <summary>The app it came from, or "".</summary>
    [JsonRequired] public string Source { get; init; } = "";
    [JsonRequired] public string Caption { get; init; } = "";
    [JsonRequired] public string Quote { get; init; } = "";
    [JsonRequired] public bool HasImage { get; init; }

    private static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    /// <summary>What a double of seconds keeps exactly, so that a note read back equals the one saved.</summary>
    private static DateTimeOffset Rounded(DateTimeOffset date) => new(date.Ticks / 10 * 10, TimeSpan.Zero);

    [JsonIgnore] public string KindName => L10n.Tr("notes.kind." + Kind.ToString().ToLowerInvariant());
    /// <summary>Segoe Fluent Icons.</summary>
    [JsonIgnore] public string Glyph => Kind switch { NoteKind.Screen => "\uE7F4", NoteKind.Selection => "\uE8D2", NoteKind.Clipboard => "\uE77F", _ => "\uE70B" };
    /// <summary>What a text entry pastes and copies.</summary>
    [JsonIgnore] public string Text => Quote.Length > 0 ? Quote : Caption;
    [JsonIgnore] public bool HasCaption => !string.IsNullOrWhiteSpace(Caption);
    [JsonIgnore] public string Title
    {
        get
        {
            var line = (Caption.Length > 0 ? Caption : Quote).Split(CommandText.Newlines, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (line is null) return KindName;
            var info = new System.Globalization.StringInfo(line);
            return info.LengthInTextElements <= 120 ? line : info.SubstringByTextElements(0, 120);
        }
    }

    public bool Matches(string search)
    {
        var query = CommandText.Fold(search.Trim());
        return query.Length == 0 || new[] { Caption, Quote, Source, KindName }.Any(t => CommandText.Fold(t).Contains(query, StringComparison.Ordinal));
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false), new DateConverter(), new IdConverter() },
    };
    internal byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Options);
    internal static ClipNote? FromJson(byte[] data)
    {
        try { return JsonSerializer.Deserialize<ClipNote>(data, Options) is { Source: not null, Caption: not null, Quote: not null } note ? note : null; }
        catch (JsonException) { return null; }
    }

    private sealed class DateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            double seconds = reader.GetDouble();
            if (!(Math.Abs(seconds) < 6e10)) throw new JsonException();
            return new(Epoch.Ticks + (long)Math.Round(seconds * 1e6) * 10, TimeSpan.Zero);
        }
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteNumberValue((value.UtcTicks - Epoch.Ticks) / 1e7);
    }
    private sealed class IdConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Guid.TryParse(reader.GetString(), out var id) ? id : throw new JsonException();
        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString().ToUpperInvariant());
    }
}

/// <summary>An entry with its number on the whole Shelf and among the entries of its kind (images or texts).</summary>
public sealed record ShelfRow(int Position, int TypePosition, ClipNote Note);

/// <summary>A local command that did not do what was asked. Message says what to do next.</summary>
public abstract class LocalCommandException(string message) : Exception(message);

public enum NoteError
{
    Unreadable, TextOnly, Position, MissingCaption, Empty, Restricted, NoSelection, NoClipboard, Disabled, NoScreenshot, NoNote, TooLarge,
    MissingImage, Copy,
    /// <summary>The Shelf holds no entry of the requested kind, so no number of that kind can exist.</summary>
    NoImages, NoTexts,
    /// <summary>The open Shelf has no selected row and the command gave no number.</summary>
    NoSelectedEntry,
}
public sealed class NoteException(NoteError kind) : LocalCommandException(L10n.Tr("notes.error." + System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString())))
{
    public NoteError Kind => kind;
}

public static class NoteScopes
{
    public static bool Includes(this NoteScope scope, ClipNote note) => scope == NoteScope.All || (note.HasImage ? scope == NoteScope.Images : scope == NoteScope.Texts);
}
