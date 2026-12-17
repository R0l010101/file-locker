using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace FileLocker;

/// <summary>
/// "Remember password on this PC": keeps an item's key in Windows Credential Manager
/// (Control Panel → Credential Manager → Windows Credentials → Generic, "FileLocker:item:…").
/// Windows encrypts it with the user's sign-in, so only this Windows account on this PC can read it.
/// The key is stored, never the password itself, so a remembered password can't leak to other files.
/// </summary>
public static class CredentialStore
{
    const string Prefix = "FileLocker:item:";
    const uint CRED_TYPE_GENERIC = 1;
    const uint CRED_PERSIST_LOCAL_MACHINE = 2;   // this PC only; never roams to other PCs
    const int ERROR_NOT_FOUND = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredEnumerate(string? filter, uint flags, out uint count, out IntPtr credentials);

    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    static string Target(Guid id) => Prefix + id.ToString("N");

    public static void Save(Guid itemId, byte[] key, string itemName)
    {
        var blob = Marshal.AllocHGlobal(key.Length);
        try
        {
            Marshal.Copy(key, 0, blob, key.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = Target(itemId),
                Comment = "File Locker: remembered password",
                UserName = itemName,
                CredentialBlobSize = (uint)key.Length,
                CredentialBlob = blob,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
            };
            if (!CredWrite(ref c, 0))
                throw new InvalidOperationException($"Windows Credential Manager refused to save the password (error {Marshal.GetLastWin32Error()}).");
        }
        finally
        {
            Marshal.Copy(new byte[key.Length], 0, blob, key.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    public static byte[]? Read(Guid itemId)
    {
        if (!CredRead(Target(itemId), CRED_TYPE_GENERIC, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(p);
            var key = new byte[c.CredentialBlobSize];
            Marshal.Copy(c.CredentialBlob, key, 0, key.Length);
            return key;
        }
        finally { CredFree(p); }
    }

    public static bool Has(Guid itemId) => Read(itemId) is { } k && k.Length > 0;

    public static void Delete(Guid itemId)
    {
        if (!CredDelete(Target(itemId), CRED_TYPE_GENERIC, 0) && Marshal.GetLastWin32Error() != ERROR_NOT_FOUND)
            throw new InvalidOperationException($"Could not remove the saved password (error {Marshal.GetLastWin32Error()}).");
    }

    /// <summary>Removes every password File Locker saved. Returns how many.</summary>
    public static int DeleteAll()
    {
        if (!CredEnumerate(Prefix + "*", 0, out uint count, out var list)) return 0;
        var targets = new List<string>();
        try
        {
            for (int i = 0; i < count; i++)
            {
                var c = Marshal.PtrToStructure<CREDENTIAL>(Marshal.ReadIntPtr(list, i * IntPtr.Size));
                targets.Add(c.TargetName);
            }
        }
        finally { CredFree(list); }
        foreach (var t in targets) CredDelete(t, CRED_TYPE_GENERIC, 0);
        return targets.Count;
    }
}
