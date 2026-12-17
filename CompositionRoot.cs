using ByteCommander.Core.Archives;
using ByteCommander.Core.Commands;
using ByteCommander.Core.Navigation;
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
        // "Features": null у файлі — так само, як відсутнє поле: усе вимкнено.
        services.AddSingleton(sp => sp.GetRequiredService<AppSettings>().Features ?? new FeatureFlags());
        services.AddSingleton(sp => new BookmarkList(sp.GetRequiredService<AppSettings>().Bookmarks));
        services.AddSingleton(sp => new CommandHistory(sp.GetRequiredService<AppSettings>().CommandHistory));

        services.AddSingleton(_ => new ArchiveSession(TextEncodings.OemCodePage(),
            new DpapiArchivePasswordStore(DpapiArchivePasswordStore.DefaultPath), PasswordPrompt.Ask));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
