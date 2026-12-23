using System.Text;

namespace ByteCommander.Services;

/// <summary>Стан файлу на диску на певну мить; за ним видно, чи його відтоді змінила інша програма.</summary>
public readonly record struct FileStamp(long Length, DateTime ModifiedUtc)
{
    /// <returns>null — файлу немає.</returns>
    public static FileStamp? Of(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? new FileStamp(fi.Length, fi.LastWriteTimeUtc) : null;
    }
}

/// <summary>Текст, який треба зберегти. <paramref name="Loaded"/> — стан файлу, коли його читали.</summary>
/// <param name="Lossy">Частину байтів тексту (свого чи перенесеного) не вдалося прочитати.</param>
/// <param name="OverReadOnly">Користувач уже погодився змінювати цей файл попри атрибут «Лише читання».</param>
public sealed record PendingText(string Path, string Text, Encoding Encoding, FileStamp? Loaded, bool Lossy = false, bool OverReadOnly = false);

/// <param name="OverReadOnly">Файл записано попри атрибут «Лише читання»: наступного разу не питати.</param>
public sealed record SavedText(string Path, Encoding Encoding, long Size, FileStamp? Stamp, bool OverReadOnly = false);

/// <param name="Canceled">Користувач відмовився; нічого не записано.</param>
/// <param name="Saved">Успішно записані файли в порядку запиту, зокрема й тоді, коли наступний зазнав збою.</param>
public sealed record SaveOutcome(bool Canceled, IReadOnlyList<SavedText> Saved, string? FailedPath = null, string? Error = null)
{
    public bool Completed => !Canceled && Error == null;
}

/// <summary>Збереження одного чи кількох текстів; спільне для редактора й порівняння.</summary>
public static class TextSave
{
    /// <summary>
    /// Спершу ставить усі запитання (файл змінено на диску чи він лише для читання; символів немає в кодуванні) і лише потім пише:
    /// відмова щодо будь-якого файлу не лишає збереженою тільки частину.
    /// </summary>
    /// <param name="confirmOverwrite">Файл змінено або видалено після читання: перезаписати?</param>
    /// <param name="confirmUtf8">Зберегти в UTF-8? Аргументи — шлях і перший непредставний символ.</param>
    /// <param name="confirmLossy">Зберегти попри втрату нечитаних байтів? Без відповіді такий файл не зберігається.</param>
    /// <param name="confirmReadOnly">Зберегти у файл з атрибутом «Лише читання»? Без відповіді такий файл не зберігається.</param>
    public static SaveOutcome Run(IReadOnlyList<PendingText> items, Func<string, bool> confirmOverwrite,
        Func<string, string, bool> confirmUtf8, Func<string, bool>? confirmLossy = null, Func<string, bool>? confirmReadOnly = null)
    {
        var ready = new List<(PendingText item, Encoding encoding, bool readOnly)>();
        foreach (var item in items)
        {
            try
            {
                if (FileStamp.Of(item.Path) != item.Loaded && !confirmOverwrite(item.Path)) return new(true, []);
                bool readOnly = AtomicWrite.IsReadOnly(item.Path);
                if (readOnly && !item.OverReadOnly && confirmReadOnly?.Invoke(item.Path) != true) return new(true, []);
                if (item.Lossy && confirmLossy?.Invoke(item.Path) != true) return new(true, []);
                if (TextEncodings.EncodingForSave(item.Text, item.Encoding, bad => confirmUtf8(item.Path, bad)) is not { } encoding)
                    return new(true, []);
                ready.Add((item, encoding, readOnly));
            }
            catch (Exception ex)
            {
                return new(false, [], item.Path, ex.Message);
            }
        }

        var saved = new List<SavedText>();
        foreach (var (item, encoding, readOnly) in ready)
        {
            try
            {
                long size = 0;
                void Write() => size = TextEncodings.WriteFile(item.Path, item.Text, encoding);
                if (readOnly) AtomicWrite.KeepingReadOnly(item.Path, Write);
                else Write();
                saved.Add(new SavedText(item.Path, encoding, size, FileStamp.Of(item.Path), item.OverReadOnly || readOnly));
            }
            catch (UnauthorizedAccessException)
            {
                return new(false, saved, item.Path, "Немає дозволу змінювати цей файл або створювати файли в його каталозі.");
            }
            catch (Exception ex)
            {
                return new(false, saved, item.Path, ex.Message);
            }
        }
        return new(false, saved);
    }

    public static string LossyMessage(string path) =>
        $"У тексті «{System.IO.Path.GetFileName(path)}» є байти, які не вдалося прочитати у вибраному кодуванні "
        + "(власні або перенесені з іншого файлу).\n\n"
        + "Якщо зберегти, замість них буде записано знаки «�» — навіть там, де ви нічого не змінювали.";

    public static string ReadOnlyMessage(string path) =>
        $"Файл «{Path.GetFileName(path)}» має атрибут «Лише читання».\n\n"
        + "Усе одно зберегти зміни? Атрибут залишиться.";

    public static string ChangedOnDiskMessage(string path) =>
        $"Файл «{Path.GetFileName(path)}» змінено або видалено після того, як його відкрили.\n\n"
        + "Перезаписати його? Зміни, зроблені іншою програмою, буде втрачено.";
}
