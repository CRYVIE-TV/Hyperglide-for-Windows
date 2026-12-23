using System.Text.Json;
using System.Text.Json.Serialization;
namespace Hyperglide.Avatar;

/// <summary>What Jarvis is doing, as far as the sphere shows it.</summary>
public enum AvatarMood { Waiting, Listening, Thinking, Working, Speaking, Asking, Failed, Done, Phone }

/// <summary>One line of JSON between Hyperglide and the sphere. To him go a state, the loudness of his voice, a point on the screen and
/// how it looks; never what was said, typed or seen.</summary>
public sealed record AvatarMessage
{
    /// <summary>"look": how and where it is shown. "mood". "sound": how the next sound swells. "clock": how far that sound is.
    /// "hush": the sound was cut off. "point": where something is clicked. Back: "ready"; "at": the square he is drawn in,
    /// in pixels; "moved": where he was put; "clicked".</summary>
    public required string Kind { get; init; }
    public AvatarMood? Mood { get; init; }
    /// <summary>A few fixed words under the sphere, so that a state never shows by colour alone.</summary>
    public string? Caption { get; init; }
    public bool? Visible { get; init; }
    /// <summary>Also there while nothing happens.</summary>
    public bool? Stays { get; init; }
    /// <summary>His middle takes clicks: a panel belongs to him.</summary>
    public bool? Click { get; init; }
    /// <summary>With a mood: something is being done on the screen for the user, whatever the mood shows.</summary>
    public bool? Busy { get; init; }
    public bool? Calm { get; init; }
    public double? Opacity { get; init; }
    /// <summary>Width and height in units of 1/96 inch.</summary>
    public int? Side { get; init; }
    /// <summary>The middle of the sphere as a share of the screen's free area (0…1); null: the lower right corner.</summary>
    public double? X { get; init; }
    public double? Y { get; init; }
    /// <summary>The screen's device name; null or gone: the main one.</summary>
    public string? Screen { get; init; }
    public int? Sound { get; init; }
    public byte[]? Shape { get; init; }
    /// <summary>Seconds into the sound.</summary>
    public double? At { get; init; }

    public string ToLine() => JsonSerializer.Serialize(this, AvatarJson.Default.AvatarMessage);
    /// <summary>Null for anything else than a message.</summary>
    public static AvatarMessage? Parse(string line)
    {
        try { return JsonSerializer.Deserialize(line, AvatarJson.Default.AvatarMessage); }
        catch (JsonException) { return null; }
    }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AvatarMessage))]
internal sealed partial class AvatarJson : JsonSerializerContext;
