using System.Security.Cryptography;
using ByteCommander.Core.Vfs;
using ByteCommander.Services;

namespace ByteCommander.Tests;

public sealed class ChecksumOperationTests : IDisposable
{
    sealed class NoSecrets : IRemoteSecretStore
    {
        public string? Read(string key) => null;
        public void Write(string key, string secret) { }
        public void Delete(string key) { }
    }

    sealed class Silent : IRemoteInteraction
    {
        public SecretAnswer? AskSecret(string prompt, bool retry) => null;
        public bool Trust(string question) => false;
    }

    readonly string root = Directory.CreateTempSubdirectory("bc-sum-").FullName;
    readonly ConnectionManager connections = new((_, _, _) => throw new IOException(), new NoSecrets(), new Silent(), new List<ConnectionProfile>());
    readonly FileOperation operation = new(new ProgressState(), (_, _) => ConflictChoice.Skip);

    public void Dispose()
    {
        connections.Dispose();
        Directory.Delete(root, true);
    }

    [Fact]
    public void Created_sum_verifies_and_detects_damage()
    {
        var file = Path.Combine(root, "копія бази.sql");
        File.WriteAllText(file, "вміст");

        var (results, existing) = operation.CreateChecksums(connections, [file], HashAlgorithmName.SHA256, false, CancellationToken.None);

        Assert.Null(Assert.Single(results).Problem);
        Assert.Empty(existing);
        Assert.Null(Assert.Single(operation.VerifyChecksums(connections, [file + ".sha256"], CancellationToken.None)).Problem);
        File.AppendAllText(file, "!");
        Assert.NotNull(Assert.Single(operation.VerifyChecksums(connections, [file + ".sha256"], CancellationToken.None)).Problem);
    }

    [Fact]
    public void Existing_sum_file_is_kept_unless_replacing()
    {
        var file = Path.Combine(root, "a.bin");
        File.WriteAllText(file, "1");
        File.WriteAllText(file + ".md5", "старе");

        var kept = operation.CreateChecksums(connections, [file], HashAlgorithmName.MD5, false, CancellationToken.None);

        Assert.Equal(file, Assert.Single(kept.Existing));
        Assert.Equal("старе", File.ReadAllText(file + ".md5"));
        operation.CreateChecksums(connections, [file], HashAlgorithmName.MD5, true, CancellationToken.None);
        Assert.StartsWith("c4ca4238a0b923820dcc509a6f75849b  a.bin", File.ReadAllText(file + ".md5"));
    }
}
