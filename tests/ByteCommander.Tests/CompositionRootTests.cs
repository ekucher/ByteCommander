using ByteCommander.Core.Commands;
using ByteCommander.Core.Navigation;
using ByteCommander.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ByteCommander.Tests;

public class CompositionRootTests
{
    [Fact]
    public void Provider_builds_and_resolves_all_registrations()
    {
        var settings = new AppSettings { ShowHidden = true };
        settings.Bookmarks.Add(@"C:\x");
        settings.CommandHistory.Add("dir");

        using var provider = CompositionRoot.Build(settings);

        Assert.Same(settings, provider.GetRequiredService<AppSettings>());
        Assert.True(provider.GetRequiredService<PanelOptions>().ShowHidden);
        var bookmarks = provider.GetRequiredService<BookmarkList>();
        Assert.Equal([@"C:\x"], bookmarks.Items);
        Assert.Equal(1, provider.GetRequiredService<CommandHistory>().Count);

        // Закладки пишуться в той самий список, що зберігається в settings.json.
        bookmarks.Toggle(@"C:\y");
        Assert.Contains(@"C:\y", settings.Bookmarks);
    }

    [Fact]
    public void Registrations_are_singletons()
    {
        using var provider = CompositionRoot.Build(new AppSettings());

        Assert.Same(provider.GetRequiredService<PanelOptions>(), provider.GetRequiredService<PanelOptions>());
        Assert.Same(provider.GetRequiredService<BookmarkList>(), provider.GetRequiredService<BookmarkList>());
        Assert.Same(provider.GetRequiredService<CommandHistory>(), provider.GetRequiredService<CommandHistory>());
    }

    [Fact]
    public void Features_are_registered_from_settings_as_singleton()
    {
        var settings = new AppSettings();
        settings.Features.AsyncNavigation = true;

        using var provider = CompositionRoot.Build(settings);

        var features = provider.GetRequiredService<FeatureFlags>();
        Assert.Same(settings.Features, features);
        Assert.Same(features, provider.GetRequiredService<FeatureFlags>());
        Assert.True(features.AsyncNavigation);
    }

    [Fact]
    public void Features_default_to_disabled()
    {
        using var provider = CompositionRoot.Build(new AppSettings());

        Assert.False(provider.GetRequiredService<FeatureFlags>().AsyncNavigation);
    }

    [Fact]
    public void Null_features_in_settings_resolve_to_defaults()
    {
        using var provider = CompositionRoot.Build(new AppSettings { Features = null! });

        Assert.False(provider.GetRequiredService<FeatureFlags>().AsyncNavigation);
    }

    [Fact]
    public void Core_does_not_reference_the_container()
    {
        var refs = typeof(PanelOptions).Assembly.GetReferencedAssemblies().Select(a => a.Name);
        Assert.DoesNotContain(refs, n => n!.StartsWith("Microsoft.Extensions.DependencyInjection", StringComparison.Ordinal));
    }
}
