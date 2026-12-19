using System.Runtime.InteropServices;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Tests;

/// <summary>Вікно входу з порожніми полями (ADR-0024): повтор після відмови, запам'ятовування й розбір буфера.</summary>
public sealed class CredentialPromptTests
{
    static EnteredCredential Entered(string user, bool remember = true) => new(new ShareCredential(user, "p"), remember);

    [Fact]
    public void Refused_credential_is_asked_again_with_the_reason_and_the_accepted_one_is_remembered()
    {
        var answers = new Queue<EnteredCredential>([Entered("wrong"), Entered("right")]);
        var errors = new List<int>();
        var remembered = new List<string>();

        int rc = CredentialPrompt.LogOn(e => { errors.Add(e); return answers.Dequeue(); },
            c => c.User == "right" ? 0 : 1326, c => remembered.Add(c.User));

        Assert.Equal(0, rc);
        Assert.Equal([0, 1326], errors);
        Assert.Equal(["right"], remembered);
    }

    [Theory]
    [InlineData("u", false)]
    [InlineData("", true)] // порожній користувач — поточний обліковий запис, зберігати нема під ким
    public void Nothing_is_remembered_without_the_checkbox_or_a_user(string user, bool remember)
    {
        bool stored = false;

        Assert.Equal(0, CredentialPrompt.LogOn(_ => Entered(user, remember), _ => 0, _ => stored = true));
        Assert.False(stored);
    }

    [Fact]
    public void Cancel_and_other_errors_end_the_logon()
    {
        int asked = 0;

        Assert.Equal(1223, CredentialPrompt.LogOn(_ => null, _ => 0, _ => { }));
        Assert.Equal(53, CredentialPrompt.LogOn(_ => { asked++; return Entered("u"); }, _ => 53, _ => Assert.Fail()));
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData("nas-user", "nas-user")]
    [InlineData(@"HOME\nas-user", @"HOME\nas-user")]
    public void Unpacks_what_the_Windows_window_returns(string user, string expected)
    {
        uint size = 0;
        CredPackAuthenticationBuffer(0, user, "p@ss", IntPtr.Zero, ref size);
        var buffer = Marshal.AllocCoTaskMem((int)size);
        try
        {
            Assert.True(CredPackAuthenticationBuffer(0, user, "p@ss", buffer, ref size));

            var credential = CredentialPrompt.Unpack(buffer, size);

            Assert.Equal((expected, "p@ss"), (credential.User, credential.Password));
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    [DllImport("credui.dll", EntryPoint = "CredPackAuthenticationBufferW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredPackAuthenticationBuffer(int flags, string user, string password, IntPtr buffer, ref uint size);
}
