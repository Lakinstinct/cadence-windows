using System.Runtime.InteropServices;
using System.Text;

namespace Cadence.Platform;

/// <summary>Where a secret lives. The point of the seam is that the rule can be tested without a Windows credential store.</summary>
public interface ICredentialBackend
{
    bool Write(string target, string account, string secret);
    string? Read(string target);
    bool Delete(string target);
}

/// <summary>
/// The app's credentials, which are Windows' and not this app's. The Mac's rule (F-063) is that no token goes in the config or the store, and the
/// Windows answer to that is the Credential Manager: a generic credential named <c>Cadence:&lt;name&gt;</c>, written for this user, readable only
/// through the operating system's own store.
///
/// Nothing here writes a file. A caller that wants a token asks this, and a caller that saves one never sees the config: that is the whole rule, and
/// the shell's tests check it by reading every byte the app has written and looking for the secret in it.
/// </summary>
public sealed class CredentialStore
{
    /// <summary>What every target starts with, so a person can find the app's credentials in the Windows UI and nothing else is touched.</summary>
    public const string TargetPrefix = "Cadence:";

    private readonly ICredentialBackend _backend;

    public CredentialStore(ICredentialBackend? backend = null) => _backend = backend ?? new WindowsCredentialBackend();

    /// <summary>The name Windows stores a credential under, which is also what a person sees in the Credential Manager.</summary>
    public static string Target(string name) =>
        string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("a credential needs a name", nameof(name)) : TargetPrefix + name.Trim();

    /// <summary>Whether this machine can keep a credential at all. False off Windows, where the backend refuses rather than pretending.</summary>
    public bool Available => _backend is not WindowsCredentialBackend || OperatingSystem.IsWindows();

    public bool Save(string name, string account, string secret)
    {
        if (string.IsNullOrEmpty(secret)) throw new ArgumentException("an empty secret is not a credential", nameof(secret));
        return _backend.Write(Target(name), account ?? string.Empty, secret);
    }

    /// <summary>The secret, or null when there is none. A missing credential is not an error: the caller asks and gets an answer.</summary>
    public string? Load(string name) => _backend.Read(Target(name));

    /// <summary>Forgets it. True when there was something to forget, so a caller can tell "removed" from "was not there".</summary>
    public bool Forget(string name) => _backend.Delete(Target(name));
}

/// <summary>
/// The Windows Credential Manager, through <c>advapi32</c>. Generic credentials, stored for this machine and this user, which is the same place
/// the Mac's Keychain answer lands on this platform.
/// </summary>
public sealed class WindowsCredentialBackend : ICredentialBackend
{
    private const uint CRED_TYPE_GENERIC = 1;
    private const uint CRED_PERSIST_LOCAL_MACHINE = 2;
    private const int ERROR_NOT_FOUND = 1168;

    public bool Write(string target, string account, string secret)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var blob = Encoding.Unicode.GetBytes(secret);
        var handle = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            var credential = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = target,
                UserName = account,
                CredentialBlob = handle.AddrOfPinnedObject(),
                CredentialBlobSize = (uint)blob.Length,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                Comment = "Cadence",
            };
            return CredWrite(ref credential, 0);
        }
        finally
        {
            handle.Free();
        }
    }

    public string? Read(string target)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var pointer)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<CREDENTIAL>(pointer);
            if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == IntPtr.Zero) return string.Empty;
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public bool Delete(string target)
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (CredDelete(target, CRED_TYPE_GENERIC, 0)) return true;
        // Nothing there is not a failure to delete; it is the state the caller wanted.
        return Marshal.GetLastWin32Error() == ERROR_NOT_FOUND ? false : false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint reserved, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint reserved);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
