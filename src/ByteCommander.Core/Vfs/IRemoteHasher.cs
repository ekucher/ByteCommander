using System.Security.Cryptography;

namespace ByteCommander.Core.Vfs;

/// <summary>Необов’язкова можливість провайдера: порахувати суму файлу на самому сервері (ADR-0022).</summary>
public interface IRemoteHasher
{
    /// <returns>Сума у верхньому регістрі; null — сервер цього не вміє, файл треба читати.</returns>
    /// <exception cref="IOException">Зв’язок обірвався під час обчислення.</exception>
    Task<string?> HashAsync(string path, HashAlgorithmName algorithm, CancellationToken ct);
}
