using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class ShareCatalogTests
{
    sealed class Secrets : IRemoteSecretStore
    {
        public Dictionary<string, string> Stored { get; } = new();
        public string? Read(string key) => Stored.GetValueOrDefault(key);
        public void Write(string key, string secret) => Stored[key] = secret;
        public void Delete(string key) => Stored.Remove(key);
    }

    readonly List<ShareProfile> profiles = [];
    readonly Secrets secrets = new();
    int changes;

    ShareCatalog Catalog() => new(profiles, secrets, () => changes++);

    static ShareProfile Share(string path, string name = "", string user = "nas-user") =>
        new() { Name = name, Path = path, User = user };

    [Theory]
    [InlineData(@"\\nas\media\", @"\\nas\media")]
    [InlineData("//192.0.2.10/media/films", @"\\192.0.2.10\media\films")]
    [InlineData(@" ""\\nas"" ", @"\\nas")]
    public void Path_is_stored_in_one_form(string input, string expected) =>
        Assert.Equal(expected, ShareCatalog.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\media")]
    [InlineData("sftp://nas/media")]
    [InlineData(@"\\?\C:\x")]
    [InlineData(@"\\nas\media\..\x")]
    public void Not_a_share_path_is_refused(string input) =>
        Assert.NotNull(Catalog().Check(null, Share(input)));

    [Fact]
    public void One_profile_per_path_and_unique_names()
    {
        var catalog = Catalog();
        catalog.Save(null, Share(@"\\nas\media", "Медіа"), null);

        Assert.NotNull(catalog.Check(null, Share(@"\\NAS\Media\")));
        Assert.NotNull(catalog.Check(null, Share(@"\\nas\backup", "медіа")));
        Assert.Null(catalog.Check(null, Share(@"\\nas\backup", "Копії")));
    }

    [Fact]
    public void Password_is_kept_only_in_the_secret_store_and_removed_with_the_profile()
    {
        var catalog = Catalog();
        var profile = Share(@"\\nas\media");
        catalog.Save(null, profile, "p@ss");

        Assert.Equal(@"\\nas\media", profile.Name);
        Assert.Equal(new ShareCredential("nas-user", "p@ss"), catalog.CredentialFor(@"\\nas\media\films"));
        Assert.DoesNotContain("p@ss", catalog.CredentialFor(@"\\nas\media")!.ToString());

        catalog.Remove(profile);
        Assert.Empty(secrets.Stored);
        Assert.Null(catalog.CredentialFor(@"\\nas\media"));
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData(@"\\other\media", "nas-user")]
    [InlineData(@"\\nas\media", "someone-else")]
    public void Password_does_not_follow_the_profile_to_another_path_or_user(string path, string user)
    {
        var catalog = Catalog();
        var profile = Share(@"\\nas\media");
        catalog.Save(null, profile, "p@ss");

        catalog.Save(profile, Share(path, user: user), null);

        Assert.Empty(secrets.Stored);
    }

    [Fact]
    public void Credential_of_the_same_share_wins_over_the_server_and_other_shares_give_nothing()
    {
        var catalog = Catalog();
        catalog.Save(null, Share(@"\\nas", "сервер", "server-user"), "s");
        catalog.Save(null, Share(@"\\nas\media", "медіа", "media-user"), "m");
        catalog.Save(null, Share(@"\\nas\media\private", "приватне", "private-user"), "x");

        Assert.Equal("media-user", catalog.CredentialFor(@"\\nas\media\films")!.User);
        Assert.Equal("private-user", catalog.CredentialFor(@"\\nas\media\private\a")!.User);
        Assert.Equal("server-user", catalog.CredentialFor(@"\\nas\backup")!.User);
        Assert.Equal("server-user", catalog.CredentialFor(@"\\nas")!.User);
        Assert.Null(catalog.CredentialFor(@"\\other\media"));
    }

    [Fact]
    public void Saving_a_password_replaces_the_one_entered_once()
    {
        var catalog = Catalog();
        var profile = Share(@"\\nas\media");
        catalog.Save(null, profile, null);
        catalog.UseOnce(profile, "once");

        catalog.Save(profile, Share(@"\\nas\media"), "stored");

        Assert.Equal("stored", catalog.CredentialFor(@"\\nas\media")!.Password);
    }

    [Fact]
    public void Password_entered_once_is_not_stored()
    {
        var catalog = Catalog();
        var profile = Share(@"\\nas\media");
        catalog.Save(null, profile, null);
        catalog.UseOnce(profile, "once");

        Assert.Equal("once", catalog.CredentialFor(@"\\nas\media")!.Password);
        Assert.Empty(secrets.Stored);
    }
}
