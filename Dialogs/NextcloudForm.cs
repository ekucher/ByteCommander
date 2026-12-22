using System.Windows;
using System.Windows.Controls;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Dialogs;

/// <summary>Частина форми підключення для Nextcloud: тека, вхід через браузер і складання WebDAV-профілю.</summary>
sealed class NextcloudForm : IDisposable
{
    readonly Window window;
    readonly TextBox address, user;
    readonly PasswordBox password;
    readonly CheckBox save;
    readonly string trustFile;
    readonly CancellationTokenSource closed = new();
    /// <summary>Скасовується із закриттям вікна; лишається чинним і після Dispose.</summary>
    readonly CancellationToken whenClosed;
    CancellationTokenSource? signingIn;
    /// <summary>Ідентифікатор, уже відомий для цієї пари «сервер, користувач».</summary>
    (string Server, string User, string Id)? known;

    public TextBox Folder { get; } = new() { ToolTip = "Тека у ваших файлах, з якої почати; порожньо — усі файли" };
    public Button BrowserLogin { get; } = new() { Content = "Увійти через браузер", HorizontalAlignment = HorizontalAlignment.Left };

    public NextcloudForm(Window window, TextBox address, TextBox user, PasswordBox password, CheckBox save, string trustFile)
    {
        this.window = window;
        this.address = address;
        this.user = user;
        this.password = password;
        this.save = save;
        this.trustFile = trustFile;
        whenClosed = closed.Token;
        BrowserLogin.Click += async (_, _) => await SignInAsync();
        window.Closed += (_, _) => closed.Cancel();
        // Пароль, виданий одним сервером, не повинен опинитися у формі з адресою іншого.
        address.TextChanged += (_, _) => signingIn?.Cancel();
    }

    public void Dispose() => closed.Dispose();

    /// <summary>Заповнює поля з наявного профілю; false — це не Nextcloud.</summary>
    public bool Load(ConnectionProfile profile)
    {
        if (!NextcloudAddress.TryRead(profile, out var server, out var id, out var folder)) return false;
        address.Text = server!.ToString();
        user.Text = profile.User;
        Folder.Text = folder;
        known = (server.ToString(), profile.User, id);
        return true;
    }

    /// <summary>Складає профіль; за потреби питає в сервера ідентифікатор користувача.</summary>
    /// <returns>null — не вийшло; причину вже показано.</returns>
    public async Task<ConnectionProfile?> BuildAsync(string name)
    {
        try
        {
            var server = NextcloudAddress.Parse(address.Text);
            var login = user.Text.Trim();
            if (login.Length == 0) throw new FormatException("Вкажіть користувача або увійдіть через браузер.");
            string id;
            if (known is { } k && k.Server == server.ToString() && k.User == login) id = k.Id;
            else if (password.Password.Length == 0)
                throw new FormatException("Вкажіть пароль застосунку або увійдіть через браузер.");
            else
            {
                var secret = password.Password;
                id = await TrustedAsync(() => NextcloudSignIn.UserIdAsync(server, login, secret, trustFile, whenClosed));
                known = (server.ToString(), login, id);
            }
            return new ConnectionProfile
            {
                Name = name,
                Protocol = server.Protocol,
                Host = server.Host,
                Port = server.Port,
                User = login,
                Auth = RemoteAuth.Password,
                Directory = server.DirectoryFor(id, Folder.Text.Trim()),
            };
        }
        catch (OperationCanceledException)
        {
            return null; // вікно закрили або не довірилися сертифікату
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
        {
            Prompts.Error(window, ex.Message);
            return null;
        }
    }

    async Task SignInAsync()
    {
        if (signingIn != null)
        {
            await signingIn.CancelAsync();
            return;
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(whenClosed);
        signingIn = cancel;
        BrowserLogin.Content = "Чекаю на браузер… Скасувати";
        try
        {
            var server = NextcloudAddress.Parse(address.Text);
            var account = await TrustedAsync(() => NextcloudSignIn.InBrowserAsync(server,
                url => window.Dispatcher.Invoke(() => ShellLauncher.ShellOpen(url.AbsoluteUri)), trustFile, cancel.Token));
            cancel.Token.ThrowIfCancellationRequested(); // адресу могли змінити, поки відповідь ішла
            user.Text = account.User;
            password.Password = account.Password;
            save.IsChecked = true;
            known = (server.ToString(), account.User, account.UserId);
            window.Activate();
        }
        catch (OperationCanceledException)
        {
            // Скасовано кнопкою, зміною адреси, закриттям вікна або відмовою довіряти сертифікату.
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception)
        {
            Prompts.Error(window, ex.Message);
        }
        finally
        {
            signingIn = null;
            BrowserLogin.Content = "Увійти через браузер";
        }
    }

    /// <summary>Мережа — поза UI-потоком; невідомий сертифікат спершу підтверджує користувач.</summary>
    async Task<T> TrustedAsync<T>(Func<Task<T>> action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await Task.Run(action);
            }
            catch (RemoteTrustException ex) when (attempt <= 2)
            {
                if (!Prompts.Confirm(window, "Перевірка сервера", ex.Message + "\n\nДовіряти й запам’ятати?", "Довіряти", dangerous: true))
                    throw new OperationCanceledException();
                ex.Accept();
            }
        }
    }
}
