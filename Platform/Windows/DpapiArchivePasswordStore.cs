using System.Security.Cryptography;
using System.Text.Json;
using ByteCommander.Core.Archives;

namespace ByteCommander.Platform.Windows;

/// <summary>
/// Паролі архівів між запусками, зашифровані DPAPI для поточного користувача Windows (ADR-0007).
/// Відкритим текстом на диск не потрапляють.
/// </summary>
sealed class DpapiArchivePasswordStore(string filePath) : IArchivePasswordStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ByteCommander", "archive-passwords.dat");

    public IReadOnlyList<string> Load() => TryRead() ?? [];

    public void Add(string password)
    {
        // Сховище, яке не вдалося прочитати, не перезаписуємо: інакше втратилися б усі попередні паролі.
        if (TryRead() is not { } list || list.Contains(password)) return;
        list.Add(password);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(list), null, DataProtectionScope.CurrentUser);
            var temp = filePath + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // Пароль лишається в пулі сесії; не зберігся лише на наступний запуск.
            System.Diagnostics.Trace.TraceWarning($"Пароль архіву не збережено на диск: {ex.GetType().Name}: {ex.Message}");
        }
    }

    List<string>? TryRead()
    {
        try
        {
            if (!File.Exists(filePath)) return [];
            var data = ProtectedData.Unprotect(File.ReadAllBytes(filePath), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<List<string>>(data) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return null;
        }
    }
}
