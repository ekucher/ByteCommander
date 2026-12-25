using ByteCommander.Core.Archives;
using ByteCommander.Core.Commands;
using ByteCommander.Core.Navigation;
using ByteCommander.Core.Vfs;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ByteCommander;

/// <summary>
/// Composition root застосунку (ADR-0018): єдине місце, що знає про контейнер DI.
/// Реєструє лише екземплярні залежності головного вікна; Core на контейнер не посилається.
/// Service locator заборонено: <see cref="App"/> резолвить залежності й передає їх у конструктор вікна.
/// </summary>
static class CompositionRoot
{
    public static ServiceProvider Build(AppSettings settings)
    {
        var services = new ServiceCollection();

        services.AddSingleton(settings);
        services.AddSingleton(new PanelOptions { ShowHidden = settings.ShowHidden });
        services.AddSingleton(sp =>
        {
            var saved = sp.GetRequiredService<AppSettings>();
            return new BookmarkList(saved.Bookmarks, saved.BookmarkLabels);
        });
        services.AddSingleton(sp => new CommandHistory(sp.GetRequiredService<AppSettings>().CommandHistory));

        services.AddSingleton(_ => new ArchiveSession(TextEncodings.OemCodePage(),
            new DpapiArchivePasswordStore(DpapiArchivePasswordStore.DefaultPath), PasswordPrompt.Ask));

        services.AddSingleton<FileSources>();
        services.AddSingleton<OpenServerEdits>();
        services.AddSingleton(_ => new ButtonBarStore());
        services.AddSingleton<IRemoteSecretStore, CredentialManagerSecretStore>();
        services.AddSingleton(sp => Connections(sp.GetRequiredService<AppSettings>(), sp.GetRequiredService<IRemoteSecretStore>()));
        services.AddSingleton(sp =>
        {
            var saved = sp.GetRequiredService<AppSettings>();
            var secrets = sp.GetRequiredService<IRemoteSecretStore>();
            return new ConnectionCatalog(saved.Connections, secrets, sp.GetRequiredService<ConnectionManager>(), saved.Save)
            {
                Shares = new ShareCatalog(saved.Shares ??= new(), secrets, saved.Save),
                CertificateTrustFile = CertificateTrustFile,
            };
        });
        services.AddSingleton(sp => new RemoteBrowser(sp.GetRequiredService<ConnectionManager>()));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    static string CertificateTrustFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ByteCommander", "trusted_certificates");

    static ConnectionManager Connections(AppSettings settings, IRemoteSecretStore secrets)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ByteCommander");
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts");
        // ~/.ssh/known_hosts лише читається: нові ключі пишуться у власний файл застосунку.
        var hosts = new KnownHosts(Path.Combine(data, "known_hosts"), ssh);
        return new ConnectionManager(ConnectionManager.DefaultFactory(hosts, CertificateTrustFile),
            secrets, new RemotePrompts(), settings.Connections);
    }
}
