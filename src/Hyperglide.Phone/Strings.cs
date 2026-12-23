using System.Runtime.CompilerServices;
namespace Hyperglide.Phone;

internal static class PhoneStrings
{
#pragma warning disable CA2255 // The texts must be there before anything asks for one.
    [ModuleInitializer] internal static void Register() => L10n.Register(typeof(PhoneStrings).Assembly);
#pragma warning restore CA2255
}
