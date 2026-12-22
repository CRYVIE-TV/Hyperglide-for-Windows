using Microsoft.Win32;
namespace Hyperglide.Platform;

/// <summary>Start with Windows: HKCU\…\Run. The user can also switch the entry off in Task Manager, which Windows keeps in StartupApproved.</summary>
public sealed class LoginItem : ILoginItem
{
    private const string Base = @"Software\Microsoft\Windows\CurrentVersion\", ValueName = ProductName.Display;
    private readonly RegistryKey root;
    private readonly string prefix, command;

    public LoginItem() : this(Registry.CurrentUser, Base, $"\"{Environment.ProcessPath}\" --login") { }
    /// <summary>Tests use a key of their own.</summary>
    internal LoginItem(RegistryKey root, string prefix, string command) => (this.root, this.prefix, this.command) = (root, prefix, command);

    /// <summary>Throws with a localized reason when Windows refuses the change.</summary>
    public bool IsEnabled
    {
        get
        {
            using var run = root.OpenSubKey(prefix + "Run");
            if (run?.GetValue(ValueName) is not string entry || !entry.Equals(command, StringComparison.OrdinalIgnoreCase)) return false;
            using var approved = root.OpenSubKey(prefix + @"Explorer\StartupApproved\Run");
            return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
        }
        set
        {
            try
            {
                using var run = root.CreateSubKey(prefix + "Run");
                if (value) run.SetValue(ValueName, command); else run.DeleteValue(ValueName, false);
                using var approved = root.OpenSubKey(prefix + @"Explorer\StartupApproved\Run", true);
                approved?.DeleteValue(ValueName, false);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                throw new InvalidOperationException(L10n.Format("login_item.error.update_failed", e.Message), e);
            }
        }
    }
}
