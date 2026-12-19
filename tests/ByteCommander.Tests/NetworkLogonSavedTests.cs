using System.ComponentModel;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>Вхід на шару збереженим паролем (ADR-0024).</summary>
public sealed class NetworkLogonSavedTests
{
    int silent, dialogs;

    NetworkLogon Logon(Func<ShareCredential?> saved, int silentResult) => new(() => IntPtr.Zero,
        (_, _) => { dialogs++; return NetworkShares.ErrorCancelled; }, _ => false,
        _ => saved(), (_, _) => { silent++; return silentResult; });

    static Task<bool> Open(NetworkLogon logon) => logon.TryAsync(@"\\nas\media", new UnauthorizedAccessException());

    [Fact]
    public async Task Saved_password_logs_on_without_a_window()
    {
        Assert.True(await Open(Logon(() => new("u", "p"), 0)));
        Assert.Equal((1, 0), (silent, dialogs));
    }

    [Fact]
    public async Task Refused_password_is_sent_once_and_again_only_after_it_changes()
    {
        var credential = new ShareCredential("u", "old");
        var logon = Logon(() => credential, 1326);

        Assert.False(await Open(logon));
        Assert.False(await Open(logon));
        Assert.Equal((1, 2), (silent, dialogs));

        credential = new("u", "new");
        await Open(logon);
        Assert.Equal(2, silent);
    }

    [Theory]
    [InlineData(86, 1)]
    [InlineData(1326, 1)]
    [InlineData(5, 2)] // права на одну шару іншим не заважають
    public async Task Wrong_password_is_not_sent_to_another_share_of_the_server(int code, int expected)
    {
        var logon = Logon(() => new("u", "p"), code);

        await Open(logon);
        await logon.TryAsync(@"\\NAS\backup", new UnauthorizedAccessException());

        Assert.Equal(expected, silent);
    }

    [Fact]
    public async Task Concurrent_shares_of_one_server_send_a_wrong_password_once()
    {
        var logon = new NetworkLogon(() => IntPtr.Zero, (_, _) => NetworkShares.ErrorCancelled, _ => false,
            _ => new("u", "p"), (_, _) =>
            {
                Interlocked.Increment(ref silent);
                Thread.Sleep(200);
                return 1326;
            });

        await Task.WhenAll(Open(logon), logon.TryAsync(@"\\nas\backup", new UnauthorizedAccessException()));

        Assert.Equal(1, silent);
    }

    [Fact]
    public async Task Network_error_does_not_mark_the_password_as_wrong()
    {
        var logon = Logon(() => new("u", "p"), 53);

        await Open(logon);
        await Open(logon);

        Assert.Equal(2, silent);
    }

    [Fact]
    public async Task Session_of_another_user_is_reported_and_nothing_else_is_tried()
    {
        var error = await Assert.ThrowsAsync<Win32Exception>(() => Open(Logon(() => new("u", "p"), 1219)));

        Assert.Contains("іншим користувачем", error.Message);
        Assert.Equal(0, dialogs);
    }

    [Fact]
    public async Task Without_a_saved_password_the_window_is_shown()
    {
        Assert.False(await Open(Logon(() => null, 0)));
        Assert.Equal((0, 1), (silent, dialogs));
    }
}
