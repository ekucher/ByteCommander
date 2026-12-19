using System.Collections.Concurrent;
using System.ComponentModel;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>
/// Вхід на мережеву шару після помилки облікових даних: спершу збереженим паролем профілю, а якщо його немає чи він
/// не підійшов — вікном входу Windows з окремого потоку, тож інтерфейс не чекає ні на сервер, ні на користувача.
/// </summary>
/// <param name="owner">Вікно-власник діалогу; викликається в потоці того, хто звернувся (UI).</param>
/// <param name="connect">Підключення з вікном входу; повертає код Win32.</param>
/// <param name="canList">Чи відкривається каталог (відрізняє відмову шари від прав на теку всередині неї).</param>
/// <param name="saved">Збережені облікові дані для шляху; null — немає.</param>
/// <param name="connectSaved">Вхід ними без вікна; повертає код Win32.</param>
public sealed class NetworkLogon(Func<IntPtr> owner, Func<string, IntPtr, int>? connect = null, Func<string, bool>? canList = null,
    Func<string, ShareCredential?>? saved = null, Func<string, ShareCredential, int>? connectSaved = null)
{
    readonly Func<string, ShareCredential, int> connectSaved =
        connectSaved ?? ((target, c) => NetworkShares.Connect(target, c.User, c.Password));
    /// <summary>
    /// Дані, які сервер уже відхилив: удруге їх не надсилаємо, поки профіль не змінять, — інакше NAS може
    /// заблокувати комп’ютер за кілька невдалих спроб. Неправильний пароль відхиляє весь сервер (Scope — його ім’я),
    /// відмова в доступі може бути правами на одну шару (Scope — вона).
    /// </summary>
    readonly ConcurrentDictionary<(string Scope, ShareCredential Credential), bool> refused = new();
    /// <summary>Спроби до одного сервера йдуть по черзі: дві панелі не надішлють той самий хибний пароль двічі.</summary>
    readonly ConcurrentDictionary<string, object> servers = new(StringComparer.Ordinal);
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
        var attempt = pending.GetOrAdd(target, t => new(() => Prompt(t, path, window)));
        int rc = await attempt.Value.WaitAsync(ct);
        if (rc == NetworkShares.ErrorCancelled) return false;
        if (rc == NetworkShares.ErrorSessionConflict)
            throw new Win32Exception(rc, "Windows уже підключена до цього сервера під іншим користувачем. " +
                                         "Відключіть наявне підключення (або вийдіть із сеансу) і спробуйте знову.");
        if (rc != 0) throw new Win32Exception(rc);
        return true;
    }

    async Task<int> Prompt(string target, string path, IntPtr window)
    {
        try
        {
            if (await Task.Run(() => TrySaved(target, path)) is { } rc) return rc;
            return await OnDialogThread(() => connect(target, window));
        }
        finally
        {
            pending.TryRemove(target, out _);
        }
    }

    /// <returns>Код Win32, якщо збережені дані вирішили справу; null — потрібне вікно входу.</returns>
    int? TrySaved(string target, string path)
    {
        if (saved?.Invoke(path) is not { } credential) return null;
        var share = target.ToLowerInvariant();
        var server = share.TrimStart('\\').Split('\\')[0];
        lock (servers.GetOrAdd(server, _ => new object()))
        {
            if (refused.ContainsKey((server, credential)) || refused.ContainsKey((share, credential))) return null;
            int rc = connectSaved(target, credential);
            if (rc is 0 or NetworkShares.ErrorSessionConflict) return rc;
            // Помилки мережі дані не компрометують.
            if (UncPath.NeedsCredentials(rc)) refused[(IsWrongPassword(rc) ? server : share, credential)] = true;
            return null;
        }
    }

    static bool IsWrongPassword(int win32Error) => win32Error is
        86      // ERROR_INVALID_PASSWORD
        or 1326; // ERROR_LOGON_FAILURE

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
