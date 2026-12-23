using System.Text.Json;
using System.Text.Json.Serialization;
namespace Hyperglide.Avatar;

/// <summary>What Jarvis is doing, as far as his face shows it.</summary>
public enum AvatarMood { Waiting, Listening, Thinking, Working, Speaking, Asking, Failed, Done, Phone }

/// <summary>One line of JSON between Hyperglide and the figure. To the figure go a state, the shape of the mouth, a point on the screen and
/// how it looks; never what was said, typed or seen.</summary>
public sealed record AvatarMessage
{
    /// <summary>"look": how and where it is shown. "mood". "mouth": the shapes of the next sound. "clock": how far that sound is.
    /// "hush": the sound was cut off. "point": where something is clicked. Back: "ready", "moved".</summary>
    public required string Kind { get; init; }
    public AvatarMood? Mood { get; init; }
    /// <summary>A few fixed words under the figure, so that a state never shows by colour alone.</summary>
    public string? Caption { get; init; }
    public bool? Visible { get; init; }
    /// <summary>At rest as a sphere instead of not at all.</summary>
    public bool? Stays { get; init; }
    public bool? Calm { get; init; }
    public double? Opacity { get; init; }
    /// <summary>Height in units of 1/96 inch.</summary>
    public int? Height { get; init; }
    /// <summary>The middle of the figure as a share of the screen's free area (0…1); null: the lower right corner.</summary>
    public double? X { get; init; }
    public double? Y { get; init; }
    /// <summary>The screen's device name; null or gone: the main one.</summary>
    public string? Screen { get; init; }
    public int? Sound { get; init; }
    public int? Rate { get; init; }
    public byte[]? Shapes { get; init; }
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
