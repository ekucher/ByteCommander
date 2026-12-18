using System.Collections.Concurrent;
using ByteCommander.Core.Vfs;

namespace ByteCommander.Core.Tests;

public sealed class VfsConnectionManagerTests
{
    static readonly VfsPath Path1 = VfsPath.Parse("sftp://u@one/x");
    static readonly VfsPath Path2 = VfsPath.Parse("sftp://u@two/x");
    static readonly CancellationToken None = CancellationToken.None;

    sealed class Provider : VfsMemoryProvider
    {
        public bool Disposed { get; private set; }
        public bool Broken { get; set; }
        public override bool IsConnected => !Disposed && !Broken;
        public override void Dispose() => Disposed = true;
    }

    sealed class Secrets : IRemoteSecretStore
    {
        public Dictionary<string, string> Saved { get; } = [];
        public string? Read(string key) => Saved.GetValueOrDefault(key);
        public bool Fail { get; set; }
        public void Write(string key, string secret)
        {
            if (Fail) throw new IOException("сховище недоступне");
            Saved[key] = secret;
        }
        public void Delete(string key) => Saved.Remove(key);
    }

    sealed class Interaction(params SecretAnswer?[] answers) : IRemoteInteraction
    {
        readonly ConcurrentQueue<SecretAnswer?> queue = new(answers);
        public ConcurrentQueue<(string Prompt, bool Retry)> Asked { get; } = new();
        public ConcurrentQueue<string> Questions { get; } = new();
        public bool TrustAnswer { get; set; } = true;

        public SecretAnswer? AskSecret(string prompt, bool retry)
        {
            Asked.Enqueue((prompt, retry));
            return queue.TryDequeue(out var answer) ? answer : null;
        }

        public bool Trust(string question)
        {
            Questions.Enqueue(question);
            return TrustAnswer;
        }
    }

    sealed class Factory
    {
        public ConcurrentQueue<(ConnectionProfile Profile, string? Secret)> Calls { get; } = new();
        public ConcurrentQueue<Provider> Created { get; } = new();
        public Func<ConnectionProfile, string?, Exception?> Fail { get; set; } = (_, _) => null;
        public TimeSpan Delay { get; set; }

        public async Task<IFileProvider> Connect(ConnectionProfile profile, string? secret, CancellationToken ct)
        {
            Calls.Enqueue((profile, secret));
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            if (Fail(profile, secret) is { } error) throw error;
            var provider = new Provider();
            Created.Enqueue(provider);
            return provider;
        }
    }

    static ConnectionProfile Profile(RemoteAuth auth = RemoteAuth.Password, string host = "one") =>
        new() { Protocol = RemoteProtocol.Sftp, Host = host, Port = 22, User = "u", Auth = auth, KeyPath = "key" };

    static ConnectionManager Manager(Factory factory, Interaction? interaction = null, Secrets? secrets = null, params ConnectionProfile[] profiles) =>
        new(factory.Connect, secrets ?? new Secrets(), interaction ?? new Interaction(), [.. profiles]);

    static Func<ConnectionProfile, string?, Exception?> Password(string right) =>
        (_, secret) => secret == right ? null : new RemoteAuthException("ні");

    [Fact]
    public async Task Returned_connection_is_reused()
    {
        var factory = new Factory();
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        IFileProvider first;
        using (var lease = await manager.RentAsync(Path1, None)) first = lease.Provider;
        using var second = await manager.RentAsync(Path1.Combine("other"), None);
        Assert.Same(first, second.Provider);
        Assert.Single(factory.Calls);
        Assert.True(manager.IsKnown(Path1));
        Assert.False(manager.IsKnown(Path2));
    }

    [Fact]
    public async Task Parallel_leases_get_separate_connections_and_pool_keeps_three()
    {
        var factory = new Factory { Delay = TimeSpan.FromMilliseconds(10) };
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        var leases = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => manager.RentAsync(Path1, None)));
        Assert.Equal(5, leases.Select(l => l.Provider).Distinct().Count());
        foreach (var lease in leases)
        {
            lease.Dispose();
            lease.Dispose(); // повторне звільнення не повертає з’єднання вдруге
        }
        Assert.Equal(3, factory.Created.Count(p => !p.Disposed));
    }

    [Fact]
    public async Task Busy_server_does_not_block_another()
    {
        var gate = new TaskCompletionSource<IFileProvider>();
        var factory = new Factory();
        using var manager = new ConnectionManager(
            (p, s, ct) => p.Host == "one" ? gate.Task : factory.Connect(p, s, ct),
            new Secrets(), new Interaction(), [Profile(RemoteAuth.Agent), Profile(RemoteAuth.Agent, "two")]);
        var slow = manager.RentAsync(Path1, None);
        using (await manager.RentAsync(Path2, None).WaitAsync(TimeSpan.FromSeconds(10))) { }
        Assert.False(slow.IsCompleted);
        gate.SetResult(new Provider());
        (await slow).Dispose();
    }

    [Fact]
    public async Task Broken_connection_is_replaced()
    {
        var factory = new Factory();
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        Provider first;
        using (var lease = await manager.RentAsync(Path1, None)) first = (Provider)lease.Provider;
        first.Broken = true;
        using var second = await manager.RentAsync(Path1, None);
        Assert.NotSame(first, second.Provider);
        Assert.True(first.Disposed);
    }

    [Fact]
    public async Task Asks_password_again_until_accepted_and_saves_only_the_accepted_one()
    {
        var factory = new Factory { Fail = Password("добрий") };
        var interaction = new Interaction(new SecretAnswer("поганий", true), new SecretAnswer("добрий", true));
        var secrets = new Secrets();
        using var manager = Manager(factory, interaction, secrets, Profile());
        using (await manager.RentAsync(Path1, None)) { }
        Assert.Equal([false, true], interaction.Asked.Select(a => a.Retry));
        Assert.Equal("добрий", Assert.Single(secrets.Saved).Value);
        Assert.Equal("ByteCommander:sftp://u@one", secrets.Saved.Keys.Single());
    }

    [Fact]
    public async Task Does_not_save_when_not_requested_but_reuses_secret_in_session()
    {
        var factory = new Factory { Fail = Password("p") };
        var interaction = new Interaction(new SecretAnswer("p", false));
        var secrets = new Secrets();
        using var manager = Manager(factory, interaction, secrets, Profile());
        using var first = await manager.RentAsync(Path1, None);
        using var second = await manager.RentAsync(Path1, None);
        Assert.Empty(secrets.Saved);
        Assert.Single(interaction.Asked);
    }

    [Fact]
    public async Task Unchecked_remember_on_retry_is_respected_by_later_connections()
    {
        var factory = new Factory { Fail = Password("новий") };
        var secrets = new Secrets();
        using var manager = Manager(factory, new Interaction(new SecretAnswer("новий", false)), secrets);
        manager.Use(Profile(), "поганий", save: true);
        using var first = await manager.RentAsync(Path1, None);
        using var second = await manager.RentAsync(Path1, None);
        Assert.Empty(secrets.Saved);
    }

    [Fact]
    public async Task Disconnect_forgets_request_to_save_password()
    {
        var factory = new Factory();
        var secrets = new Secrets();
        using var manager = Manager(factory, new Interaction(new SecretAnswer("p", false)), secrets, Profile());
        manager.Use(Profile(), "p", save: true);
        manager.Disconnect(Path1);
        using var lease = await manager.RentAsync(Path1, None);
        Assert.Empty(secrets.Saved);
    }

    [Fact]
    public async Task Failing_secret_store_does_not_fail_connection()
    {
        var factory = new Factory();
        var secrets = new Secrets { Fail = true };
        using var manager = Manager(factory, secrets: secrets);
        manager.Use(Profile(), "p", save: true);
        using (var lease = await manager.RentAsync(Path1, None)) Assert.True(lease.Provider.IsConnected);
        secrets.Fail = false;
        using var held = await manager.RentAsync(Path1, None);
        using var another = await manager.RentAsync(Path1, None); // нове з’єднання — нова спроба зберегти
        Assert.Equal("p", secrets.Saved.Values.Single());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Connection_finished_after_disconnect_or_new_login_is_not_kept(bool disconnect)
    {
        var started = new TaskCompletionSource();
        var gate = new TaskCompletionSource<IFileProvider>();
        var factory = new Factory();
        int calls = 0;
        using var manager = new ConnectionManager((p, s, ct) =>
        {
            if (Interlocked.Increment(ref calls) > 1) return factory.Connect(p, s, ct);
            started.SetResult();
            return gate.Task;
        }, new Secrets(), new Interaction(), [Profile(RemoteAuth.Agent)]);
        var pending = manager.RentAsync(Path1, None);
        await started.Task;
        if (disconnect) manager.Disconnect(Path1);
        else manager.Use(Profile(), "новий");
        var stale = new Provider();
        gate.SetResult(stale);
        (await pending).Dispose();

        Assert.True(stale.Disposed);
        Assert.Equal(!disconnect, manager.IsKnown(Path1));
        using var next = await manager.RentAsync(Path1, None);
        Assert.Equal(disconnect ? null : "новий", factory.Calls.Single().Secret);
    }

    [Fact]
    public async Task Saved_secret_needs_no_prompt_and_stale_one_is_replaced()
    {
        var factory = new Factory { Fail = Password("новий") };
        var interaction = new Interaction(new SecretAnswer("новий", true));
        var secrets = new Secrets { Saved = { ["ByteCommander:sftp://u@one"] = "старий" } };
        using var manager = Manager(factory, interaction, secrets, Profile());
        using (await manager.RentAsync(Path1, None)) { }
        Assert.Equal(["старий", "новий"], factory.Calls.Select(c => c.Secret));
        Assert.Equal("новий", secrets.Saved.Values.Single());
    }

    [Fact]
    public async Task Key_passphrase_is_asked_only_after_failure_and_never_saved()
    {
        var factory = new Factory { Fail = Password("фраза") };
        var interaction = new Interaction(new SecretAnswer("фраза", true));
        var secrets = new Secrets();
        using var manager = Manager(factory, interaction, secrets, Profile(RemoteAuth.KeyFile));
        using (await manager.RentAsync(Path1, None)) { }
        Assert.Equal([null, "фраза"], factory.Calls.Select(c => c.Secret));
        Assert.Contains("key", Assert.Single(interaction.Asked).Prompt);
        Assert.Empty(secrets.Saved);
    }

    [Fact]
    public async Task Gives_up_after_repeated_rejections_without_saving()
    {
        var factory = new Factory { Fail = Password("ніколи") };
        var interaction = new Interaction([.. Enumerable.Range(0, 10).Select(i => new SecretAnswer("x" + i, true))]);
        var secrets = new Secrets();
        using var manager = Manager(factory, interaction, secrets, Profile());
        await Assert.ThrowsAsync<RemoteAuthException>(() => manager.RentAsync(Path1, None));
        Assert.Equal(4, factory.Calls.Count);
        Assert.Empty(secrets.Saved);
        Assert.False(manager.IsKnown(Path1));
    }

    [Fact]
    public async Task Rejected_agent_login_is_not_replaced_by_password_prompt()
    {
        var factory = new Factory { Fail = (_, _) => new RemoteAuthException("ні") };
        var interaction = new Interaction();
        using var manager = Manager(factory, interaction);
        await Assert.ThrowsAsync<RemoteAuthException>(() => manager.RentAsync(Path1, None));
        Assert.Equal(RemoteAuth.Agent, Assert.Single(factory.Calls).Profile.Auth);
        Assert.Empty(interaction.Asked);
    }

    [Fact]
    public async Task Cancelled_prompt_cancels_connection()
    {
        var factory = new Factory();
        using var manager = Manager(factory, new Interaction((SecretAnswer?)null), null, Profile());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.RentAsync(Path1, None));
        Assert.Empty(factory.Calls);
    }

    [Fact]
    public async Task Cancelled_token_stops_waiting_connection()
    {
        var factory = new Factory { Delay = TimeSpan.FromMinutes(1) };
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        using var cts = new CancellationTokenSource();
        var first = manager.RentAsync(Path1, cts.Token);
        var second = manager.RentAsync(Path1, cts.Token);
        cts.CancelAfter(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    [Fact]
    public async Task Parallel_first_connections_ask_password_once()
    {
        var factory = new Factory { Delay = TimeSpan.FromMilliseconds(20), Fail = Password("p") };
        var interaction = new Interaction(new SecretAnswer("p", false));
        using var manager = Manager(factory, interaction, null, Profile());
        var leases = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => manager.RentAsync(Path1, None)));
        Assert.Single(interaction.Asked);
        foreach (var lease in leases) lease.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unknown_server_is_accepted_only_with_consent(bool consent)
    {
        bool accepted = false;
        var factory = new Factory { Fail = (_, _) => accepted ? null : new RemoteTrustException("невідомий ключ", () => accepted = true) };
        var interaction = new Interaction { TrustAnswer = consent };
        using var manager = Manager(factory, interaction, null, Profile(RemoteAuth.Agent));
        if (consent) (await manager.RentAsync(Path1, None)).Dispose();
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.RentAsync(Path1, None));
        Assert.Equal(consent, accepted);
        Assert.Equal("невідомий ключ", Assert.Single(interaction.Questions));
    }

    [Fact]
    public async Task Disconnect_closes_idle_and_forgets_session_password()
    {
        var factory = new Factory { Fail = Password("p") };
        var interaction = new Interaction(new SecretAnswer("p", false), new SecretAnswer("p", false));
        using var manager = Manager(factory, interaction, null, Profile());
        using (await manager.RentAsync(Path1, None)) { }
        manager.Disconnect(Path1);
        Assert.True(factory.Created.Single().Disposed);
        Assert.False(manager.IsKnown(Path1));
        using (await manager.RentAsync(Path1, None)) { }
        Assert.Equal(2, interaction.Asked.Count);
    }

    [Fact]
    public async Task Lease_taken_before_disconnect_does_not_return_to_pool()
    {
        var factory = new Factory();
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        var lease = await manager.RentAsync(Path1, None);
        manager.Disconnect(Path1);
        lease.Dispose();
        Assert.True(((Provider)lease.Provider).Disposed);
    }

    [Fact]
    public async Task New_login_parameters_replace_old_connections()
    {
        var factory = new Factory();
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        var old = await manager.RentAsync(Path1, None);
        manager.Use(Profile(RemoteAuth.Password), "інший");
        old.Dispose();
        using var fresh = await manager.RentAsync(Path1, None);
        Assert.NotSame(old.Provider, fresh.Provider);
        Assert.Equal("інший", factory.Calls.Last().Secret);
    }

    [Fact]
    public async Task Run_returns_connection_even_when_action_fails()
    {
        var factory = new Factory();
        using var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        await Assert.ThrowsAsync<IOException>(() => manager.RunAsync<int>(Path1, _ => throw new IOException(), None));
        Assert.Equal(1, await manager.RunAsync(Path1, _ => Task.FromResult(1), None));
        Assert.Single(factory.Calls);
    }

    [Fact]
    public async Task Dispose_closes_idle_and_later_returned_connections()
    {
        var factory = new Factory();
        var manager = Manager(factory, profiles: Profile(RemoteAuth.Agent));
        var held = await manager.RentAsync(Path1, None);
        (await manager.RentAsync(Path1, None)).Dispose();
        manager.Dispose();
        held.Dispose();
        Assert.All(factory.Created, p => Assert.True(p.Disposed));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.RentAsync(Path1, None));
    }
}
