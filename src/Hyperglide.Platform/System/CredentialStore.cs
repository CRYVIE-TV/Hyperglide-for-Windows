using System.ComponentModel;
using Windows.Win32.Security.Credentials;
namespace Hyperglide.Platform;

/// <summary>Secrets as generic credentials "Hyperglide:&lt;name&gt;" of the current Windows user on this PC.</summary>
public sealed class CredentialStore : ISecretStore
{
    public const string Prefix = "Hyperglide:";
    private const int MaxBytes = 2560; // CRED_MAX_CREDENTIAL_BLOB_SIZE

    public unsafe string? Read(string name)
    {
        if (!PInvoke.CredRead(Prefix + name, CRED_TYPE.CRED_TYPE_GENERIC, out CREDENTIALW* credential))
            return Marshal.GetLastPInvokeError() == (int)WIN32_ERROR.ERROR_NOT_FOUND ? null : throw Failure("read");
        try { return Encoding.UTF8.GetString(credential->CredentialBlob, (int)credential->CredentialBlobSize); }
        finally { PInvoke.CredFree(credential); }
    }

    public unsafe void Write(string name, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            if (bytes.Length > MaxBytes) throw new ArgumentException(L10n.Tr("platform.secret.too_long"));
            fixed (char* target = Prefix + name)
            fixed (char* user = Environment.UserName)
            fixed (byte* blob = bytes)
            {
                CREDENTIALW credential = default;
                credential.Type = CRED_TYPE.CRED_TYPE_GENERIC;
                credential.TargetName = target;
                credential.UserName = user;
                credential.CredentialBlob = blob;
                credential.CredentialBlobSize = (uint)bytes.Length;
                credential.Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE;
                if (!PInvoke.CredWrite(&credential, 0)) throw Failure("write");
            }
        }
        finally { Array.Clear(bytes); }
    }

    public void Delete(string name)
    {
        if (!PInvoke.CredDelete(Prefix + name, CRED_TYPE.CRED_TYPE_GENERIC) && Marshal.GetLastPInvokeError() != (int)WIN32_ERROR.ERROR_NOT_FOUND) throw Failure("delete");
    }

    private static InvalidOperationException Failure(string verb)
    {
        var reason = new Win32Exception(Marshal.GetLastPInvokeError());
        return new(L10n.Format("platform.secret." + verb + "_failed", reason.Message), reason);
    }
}
