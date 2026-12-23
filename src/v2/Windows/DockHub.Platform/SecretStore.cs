using System.Runtime.InteropServices;
using System.Text;
using DockHub.Core.Diagnostics;

namespace DockHub.Platform;

/// <summary>
/// Secrets (the assistant's API keys, widget tokens) in Windows Credential Manager, under "DockHub/&lt;name&gt;" for the
/// signed-in user. They never go into config.json, a backup or sync. The Mac keeps them in the Keychain (KeychainStore).
/// </summary>
public static class SecretStore
{
    private const string Prefix = "DockHub/";
    private const int CredTypeGeneric = 1;
    private const int PersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    /// <summary>The secret, or null when none is saved.</summary>
    public static string? Get(string name)
    {
        try
        {
            if (!CredRead(Prefix + name, CredTypeGeneric, 0, out var pointer)) return null;
            try
            {
                var credential = Marshal.PtrToStructure<Credential>(pointer);
                if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == IntPtr.Zero) return null;
                var bytes = new byte[credential.CredentialBlobSize];
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.Unicode.GetString(bytes);
            }
            finally
            {
                CredFree(pointer);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"couldn't read a secret from Credential Manager: {ex.Message}");
            return null;
        }
    }

    public static bool Has(string name) => !string.IsNullOrEmpty(Get(name));

    /// <summary>Saves the secret; an empty value deletes it.</summary>
    public static void Set(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            CredDelete(Prefix + name, CredTypeGeneric, 0);
            return;
        }
        var bytes = Encoding.Unicode.GetBytes(value.Trim());
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = Prefix + name,
                Comment = "DockHub",
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = PersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0))
                Log.Warn($"Couldn't save a secret to Credential Manager (error {Marshal.GetLastWin32Error()})");
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    /// <summary>A secret 1.x kept encrypted for this Windows user (DPAPI, Base64); null when it can't be opened here.</summary>
    public static string? Unseal(string value)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var input = new Blob { Size = bytes.Length, Data = pinned.AddrOfPinnedObject() };
                if (!CryptUnprotectData(ref input, 0, 0, 0, 0, 1 /* never ask */, out var output)) return null;
                try
                {
                    var plain = new byte[output.Size];
                    Marshal.Copy(output.Data, plain, 0, plain.Length);
                    return Encoding.UTF8.GetString(plain);
                }
                finally
                {
                    LocalFree(output.Data);
                }
            }
            finally
            {
                pinned.Free();
            }
        }
        catch (FormatException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
