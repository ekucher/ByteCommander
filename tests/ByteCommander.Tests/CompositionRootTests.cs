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
        Assert.NotNull(provider.GetRequiredService<BookmarkList>());
        Assert.NotNull(provider.GetRequiredService<CommandHistory>());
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
    public void Core_does_not_reference_the_container()
    {
        var refs = typeof(PanelOptions).Assembly.GetReferencedAssemblies().Select(a => a.Name);
        Assert.DoesNotContain(refs, n => n!.StartsWith("Microsoft.Extensions.DependencyInjection", StringComparison.Ordinal));
    }
}
