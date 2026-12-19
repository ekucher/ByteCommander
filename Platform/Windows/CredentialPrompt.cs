using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Platform.Windows;

/// <summary>Введене у вікні входу.</summary>
public sealed record EnteredCredential(ShareCredential Credential, bool Remember);

/// <summary>
/// Системне вікно облікових даних із порожніми полями. Вікно входу <c>WNetAddConnection3</c> саме підставляє
/// поточний обліковий запис, і прибрати його параметрами не можна (ADR-0024).
/// </summary>
public static class CredentialPrompt
{
    /// <summary>
    /// Питає дані й входить, доки сервер їх не прийме, користувач не скасує чи не станеться інша помилка.
    /// Повертає код Win32: 0 — успіх, <see cref="NetworkShares.ErrorCancelled"/> — скасовано.
    /// </summary>
    /// <param name="ask">Вікно входу; аргумент — код відмови попередньої спроби (0 — перша). null — скасовано.</param>
    internal static int LogOn(Func<int, EnteredCredential?> ask, Func<ShareCredential, int> connect, Action<ShareCredential> remember)
    {
        for (int error = 0; ;)
        {
            if (ask(error) is not { } entered) return NetworkShares.ErrorCancelled;
            int rc = connect(entered.Credential);
            if (rc == 0 && entered.Remember && entered.Credential.User.Length > 0) remember(entered.Credential);
            if (!UncPath.NeedsCredentials(rc)) return rc;
            error = rc;
        }
    }

    /// <summary>Показує вікно. Потребує STA-потоку.</summary>
    public static EnteredCredential? Ask(IntPtr owner, string server, int error)
    {
        var info = new Info
        {
            Size = Marshal.SizeOf<Info>(),
            Parent = owner,
            Caption = "Введення мережевих облікових даних",
            Message = "Введіть облікові дані для підключення до " + server,
        };
        uint package = 0;
        bool save = false;
        int rc = CredUIPromptForWindowsCredentials(ref info, error, ref package, IntPtr.Zero, 0,
            out var buffer, out uint size, ref save, Generic | Checkbox);
        if (rc == NetworkShares.ErrorCancelled) return null;
        if (rc != 0) throw new Win32Exception(rc);
        try
        {
            return new EnteredCredential(Unpack(buffer, size), save);
        }
        finally
        {
            Clear(buffer, (int)size);
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    /// <summary>Зберігає дані так само, як «Запам’ятати» у вікні Windows: обліковий запис для сервера.</summary>
    /// <exception cref="Win32Exception">Сховище їх не прийняло.</exception>
    public static void Remember(string server, ShareCredential credential)
    {
        var bytes = Encoding.Unicode.GetBytes(credential.Password);
        var blob = Marshal.AllocHGlobal(bytes.Length + 1);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential
            {
                Type = DomainPassword,
                TargetName = server,
                UserName = credential.User,
                BlobSize = (uint)bytes.Length,
                Blob = blob,
                Persist = PersistLocalMachine,
            };
            if (!CredWrite(ref c, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Array.Clear(bytes);
            Clear(blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    internal static ShareCredential Unpack(IntPtr buffer, uint size)
    {
        int userLength = 513, domainLength = 338, passwordLength = 257;
        var user = new char[userLength];
        var domain = new char[domainLength];
        var password = new char[passwordLength];
        try
        {
            if (!CredUnPackAuthenticationBuffer(0, buffer, size, user, ref userLength, domain, ref domainLength, password, ref passwordLength))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var name = Text(user);
            return new ShareCredential(Text(domain) is { Length: > 0 } d ? d + @"\" + name : name, Text(password));
        }
        finally
        {
            Array.Clear(password);
        }
    }

    static string Text(char[] buffer) => new(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0')));

    static void Clear(IntPtr buffer, int length)
    {
        for (int i = 0; i < length; i++) Marshal.WriteByte(buffer, i, 0);
    }

    const int Generic = 0x1, Checkbox = 0x2;
    const uint DomainPassword = 2, PersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Info
    {
        public int Size;
        public IntPtr Parent;
        public string Message;
        public string Caption;
        public IntPtr Banner;
    }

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

    [DllImport("credui.dll", EntryPoint = "CredUIPromptForWindowsCredentialsW", CharSet = CharSet.Unicode)]
    static extern int CredUIPromptForWindowsCredentials(ref Info info, int authError, ref uint package, IntPtr inBuffer,
        uint inSize, out IntPtr outBuffer, out uint outSize, ref bool save, int flags);

    [DllImport("credui.dll", EntryPoint = "CredUnPackAuthenticationBufferW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredUnPackAuthenticationBuffer(int flags, IntPtr buffer, uint size, [Out] char[] user, ref int userLength,
        [Out] char[] domain, ref int domainLength, [Out] char[] password, ref int passwordLength);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref Credential credential, uint flags);
}
