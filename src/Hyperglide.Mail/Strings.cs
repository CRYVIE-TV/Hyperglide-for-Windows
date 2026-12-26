using System.Runtime.CompilerServices;
namespace Hyperglide.Mail;

internal static class MailStrings
{
#pragma warning disable CA2255 // The texts must be there before anything asks for one.
    [ModuleInitializer] internal static void Register() => L10n.Register(typeof(MailStrings).Assembly);
#pragma warning restore CA2255
}
