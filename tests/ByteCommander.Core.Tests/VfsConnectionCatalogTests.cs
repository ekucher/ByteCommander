using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class VfsConnectionCatalogTests
{
    sealed class Secrets : IRemoteSecretStore
    {
        public Dictionary<string, string> Saved { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? Read(string key) => Saved.GetValueOrDefault(key);
        public void Write(string key, string secret) => Saved[key] = secret;
        public void Delete(string key) => Saved.Remove(key);
    }

    sealed class Silent : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => false;
    }

    readonly List<ConnectionProfile> profiles = [];
    readonly Secrets secrets = new();
    int saves;

    ConnectionCatalog Catalog() => new(profiles, secrets,
        new ConnectionManager((_, _, _) => throw new IOException(), secrets, new Silent(), profiles), () => saves++);

    static ConnectionProfile Ftp(string host, string name = "", RemoteAuth auth = RemoteAuth.Password) =>
        new() { Name = name, Protocol = RemoteProtocol.Ftp, Host = host, Port = 21, User = "u", Auth = auth };

    static string Key(ConnectionProfile p) => "ByteCommander:" + p.ToPath().Endpoint;

    [Fact]
    public void New_profile_gets_address_as_name_and_password_is_stored()
    {
        var profile = Ftp("one");
        Catalog().Save(null, profile, "p");

        Assert.Equal(profile.ToPath().Endpoint, Assert.Single(profiles).Name);
        Assert.Equal("p", secrets.Saved[Key(profile)]);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void Renaming_keeps_one_profile_and_its_password()
    {
        var catalog = Catalog();
        var old = Ftp("one", "A");
        catalog.Save(null, old, "p");

        catalog.Save(old, Ftp("ONE", "B"), null);

        Assert.Equal("B", Assert.Single(profiles).Name);
        Assert.Equal("p", secrets.Saved[Key(old)]);
    }

    [Theory]
    [InlineData("two", RemoteAuth.Password)]
    [InlineData("one", RemoteAuth.KeyFile)]
    public void Changing_server_or_auth_forgets_the_old_password(string host, RemoteAuth auth)
    {
        var catalog = Catalog();
        var old = Ftp("one", "A");
        catalog.Save(null, old, "p");
        var changed = Ftp(host, "A", auth);
        changed.KeyPath = "k";

        catalog.Save(old, changed, null);

        Assert.Empty(secrets.Saved);
    }

    [Fact]
    public void Removing_deletes_the_password()
    {
        var catalog = Catalog();
        var profile = Ftp("one", "A");
        catalog.Save(null, profile, "p");

        catalog.Remove(profile);

        Assert.Empty(profiles);
        Assert.Empty(secrets.Saved);
    }

    [Fact]
    public void Same_server_and_same_name_are_refused()
    {
        var catalog = Catalog();
        catalog.Save(null, Ftp("one", "A"), null);

        Assert.NotNull(catalog.Check(null, Ftp("ONE", "B")));
        Assert.NotNull(catalog.Check(null, Ftp("two", "a")));
        Assert.Null(catalog.Check(null, Ftp("two", "B")));
        Assert.Null(catalog.Check(profiles[0], Ftp("one", "A")));
        Assert.Throws<InvalidOperationException>(() => catalog.Save(null, Ftp("one", "C"), null));
    }

    [Fact]
    public void Invalid_address_and_missing_key_file_are_refused()
    {
        var catalog = Catalog();

        Assert.NotNull(catalog.Check(null, Ftp("")));
        Assert.NotNull(catalog.Check(null, Ftp("one", auth: RemoteAuth.KeyFile)));
    }
}
