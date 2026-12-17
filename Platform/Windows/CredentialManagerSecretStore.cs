using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Platform.Windows;

/// <summary>Паролі серверів у Windows Credential Manager (ADR-0005).</summary>
public sealed class CredentialManagerSecretStore : IRemoteSecretStore
{
    const uint Generic = 1, PersistLocalMachine = 2;
    const int NotFound = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    public string? Read(string key)
    {
        if (!CredRead(key, Generic, 0, out var pointer)) return null;
        try
        {
            var c = Marshal.PtrToStructure<Credential>(pointer);
            var bytes = new byte[c.BlobSize];
            if (bytes.Length > 0) Marshal.Copy(c.Blob, bytes, 0, bytes.Length);
            return Encoding.Unicode.GetString(bytes);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Write(string key, string secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length + 1);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential
            {
                Type = Generic,
                TargetName = key,
                BlobSize = (uint)bytes.Length,
                Blob = blob,
                Persist = PersistLocalMachine,
                UserName = "ByteCommander",
            };
            if (!CredWrite(ref c, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    public void Delete(string key)
    {
        if (!CredDelete(key, Generic, 0) && Marshal.GetLastWin32Error() is var error && error != NotFound)
            throw new Win32Exception(error);
    }
}
