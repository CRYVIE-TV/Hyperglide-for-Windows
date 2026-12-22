using System.Runtime.CompilerServices;
namespace Hyperglide.Voice;

internal static class VoiceModule
{
#pragma warning disable CA2255 // The strings have to be there before the first class of this project is used.
    [ModuleInitializer]
    internal static void Register() => L10n.Register(typeof(VoiceModule).Assembly);
#pragma warning restore CA2255
}
