using System.Runtime.CompilerServices;
namespace Hyperglide.Platform;

internal static class PlatformModule
{
#pragma warning disable CA2255 // The strings must be registered before the first L10n lookup from any class here.
    [ModuleInitializer]
    internal static void Register() => L10n.Register(typeof(PlatformModule).Assembly);
#pragma warning restore CA2255
}
