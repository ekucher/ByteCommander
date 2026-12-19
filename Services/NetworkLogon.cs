using System.Collections.Concurrent;
using System.ComponentModel;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Вхід на мережеву шару після помилки облікових даних: вікно входу Windows показується з окремого потоку,
/// тож інтерфейс не чекає ні на сервер, ні на користувача.
/// </summary>
/// <param name="owner">Вікно-власник діалогу; викликається в потоці того, хто звернувся (UI).</param>
/// <param name="connect">Підключення з вікном входу; повертає код Win32.</param>
/// <param name="canList">Чи відкривається каталог (відрізняє відмову шари від прав на теку всередині неї).</param>
public sealed class NetworkLogon(Func<IntPtr> owner, Func<string, IntPtr, int>? connect = null, Func<string, bool>? canList = null)
{
    readonly Func<string, IntPtr, int> connect = connect ?? NetworkShares.Connect;
    readonly Func<string, bool> canList = canList ?? LocalPaths.CanList;
    /// <summary>Відкриті вікна входу за ресурсом: дві панелі на одному сервері чекають одне вікно.</summary>
    readonly ConcurrentDictionary<string, Lazy<Task<int>>> pending = new(StringComparer.OrdinalIgnoreCase);

    /// <returns>true — увійшли, читання варто повторити; false — вхід не допоможе або його скасовано.</returns>
    /// <exception cref="Win32Exception">Увійти не вдалося.</exception>
    /// <param name="ct">Скасування відпускає того, хто чекає; уже відкрите вікно лишається користувачеві.</param>
    public async Task<bool> TryAsync(string path, Exception error, CancellationToken ct = default)
    {
        var window = owner();
        int code = UncPath.Win32ErrorOf(error);
        if (await Task.Run(() => UncPath.LogonTarget(path, code, canList), ct).WaitAsync(ct) is not { } target) return false;
        // Користувач уже пішов в інше місце — вікно входу не показуємо.
        ct.ThrowIfCancellationRequested();
        var attempt = pending.GetOrAdd(target, t => new(() => Prompt(t, window)));
        int rc = await attempt.Value.WaitAsync(ct);
        if (rc == NetworkShares.ErrorCancelled) return false;
        if (rc != 0) throw new Win32Exception(rc);
        return true;
    }

    async Task<int> Prompt(string target, IntPtr window)
    {
        try
        {
            return await OnDialogThread(() => connect(target, window));
        }
        finally
        {
            pending.TryRemove(target, out _);
        }
    }

    /// <summary>Діалоги Windows потребують STA-потоку, якого в пулі немає.</summary>
    static Task<int> OnDialogThread(Func<int> work)
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
