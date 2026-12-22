using System.Runtime.CompilerServices;
namespace Hyperglide.Settings;

internal static class Module
{
#pragma warning disable CA2255 // The texts must be there before the first window, whoever asks first.
    [ModuleInitializer] internal static void Register() => L10n.Register(typeof(Module).Assembly);
#pragma warning restore CA2255
}
