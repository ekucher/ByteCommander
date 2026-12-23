namespace ByteCommander.Services;

/// <summary>Безпечний запис файлів: через тимчасовий файл із атомарною заміною, робота з атрибутом ReadOnly.</summary>
public static class AtomicWrite
{
    /// <summary>
    /// Пише новий вміст у тимчасовий файл поруч із <paramref name="dst"/> і лише після успіху атомарно
    /// замінює ним призначення. При збої чи скасуванні наявний файл лишається недоторканим.
    /// </summary>
    /// <param name="keepDestinationMetadata">
    /// Редагування наявного файлу на місці: зберегти його атрибути, дату створення й права (File.Replace).
    /// Якщо в файлу є інші імена — жорсткі посилання чи він сам символьне посилання, — заміна розірвала б
    /// зв’язок, тож готовий вміст копіюється поверх наявного файлу (його бачать усі імена).
    /// Без цього прапорця призначення просто замінюється (атрибути виставляє той, хто викликає).
    /// </param>
    public static void WriteViaTemp(string dst, Action<string> write, bool keepDestinationMetadata = false)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(dst)!, TempNameFor(Path.GetFileName(dst)));
        try
        {
            write(tmp);
            if (File.Exists(dst) && keepDestinationMetadata)
            {
                if (HasOtherNames(dst)) OverwriteInPlace(tmp, dst);
                else File.Replace(tmp, dst, null, ignoreMetadataErrors: true);
                return;
            }
            WithoutReadOnly(dst, () => File.Move(tmp, dst, overwrite: true));
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    internal const string TempExtension = ".bctmp";

    /// <summary>
    /// Ім’я тимчасового файлу поруч із <paramref name="name"/>. Службова частина займає 40 знаків, тому довге ім’я
    /// вкорочується: інакше файл з іменем понад 215 знаків (межа NTFS — 255) не можна було б ні скопіювати, ні зберегти.
    /// </summary>
    internal static string TempNameFor(string name, string? id = null, string extension = TempExtension)
    {
        const int Keep = 60;
        // Не розрізати сурогатну пару: половинка в UTF-8 стала б іншим іменем, і тимчасовий файл на сервері загубився б.
        int cut = name.Length <= Keep ? name.Length : char.IsHighSurrogate(name[Keep - 1]) ? Keep - 1 : Keep;
        return $".{name[..cut]}.{id ?? Guid.NewGuid().ToString("N")}{extension}";
    }

    /// <summary>До вмісту файлу ведуть інші імена: він — символьне посилання або має кілька жорстких посилань.</summary>
    static bool HasOtherNames(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget != null || NativeMethods.HardLinkCount(path) > 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Переписати вміст наявного файлу (вже повністю підготовленим тимчасовим) без заміни самого файлу.
    /// Відкриття з FileMode.Open іде за символьним посиланням до цілі.
    /// </summary>
    static void OverwriteInPlace(string source, string dst)
    {
        using var input = SharedFile.OpenShared(source, FileOptions.SequentialScan);
        using var output = new FileStream(dst, FileMode.Open, FileAccess.Write, FileShare.Read);
        input.CopyTo(output);
        output.SetLength(output.Position);
    }

    public static void ClearReadOnly(string path)
    {
        try
        {
            var a = File.GetAttributes(path);
            if (a.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
        }
        catch
        {
            // якщо не вдалося — наступна операція повідомить про справжню причину
        }
    }

    /// <summary>
    /// Виконати <paramref name="action"/> над файлом, тимчасово знявши ReadOnly. Якщо дія не вдалася, атрибут
    /// повертається: невдала заміна чи видалення не повинні залишати файл незахищеним.
    /// </summary>
    public static void WithoutReadOnly(string path, Action action)
    {
        bool wasReadOnly = File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);
        // Атрибути спільні для всіх жорстких посилань файлу. Інше ім’я треба дізнатися заздалегідь: через нього
        // атрибут повертається, коли це ім’я вже видалено чи замінено. Відкритий дескриптор тут не годиться —
        // він не дав би замінити файл.
        var otherName = wasReadOnly ? NativeMethods.OtherHardLink(path) : null;
        if (wasReadOnly) ClearReadOnly(path);
        try
        {
            action();
            if (otherName != null) SetReadOnly(otherName);
        }
        catch when (wasReadOnly)
        {
            SetReadOnly(path);
            throw;
        }
    }

    /// <summary>Чи захищено вміст файлу атрибутом «Лише читання»; для символьного посилання — вміст його цілі.</summary>
    public static bool IsReadOnly(string path)
    {
        var target = ContentPath(path);
        return File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly);
    }

    /// <summary>Переписати файл на місці попри «Лише читання»; атрибут лишається й після запису.</summary>
    public static void KeepingReadOnly(string path, Action write)
    {
        var target = ContentPath(path);
        WithoutReadOnly(target, write);
        SetReadOnly(target);
    }

    /// <summary>Файл, у якому лежить вміст: сам <paramref name="path"/> або кінцева ціль символьного посилання.</summary>
    static string ContentPath(string path)
    {
        try
        {
            // ResolveLinkTarget для відсутнього файлу кидає виняток, а видалений зовні файл зберігається наново.
            var file = new FileInfo(path);
            return file.LinkTarget == null ? path : file.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ціль не визначити; якщо писати справді не можна, про це скаже сам запис.
            return path;
        }
    }

    static void SetReadOnly(string path)
    {
        try { File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly); }
        catch { /* дію вже виконано або важливіша її власна помилка */ }
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* найкраще зусилля: зайвий чи тимчасовий файл не вартий помилки */ }
    }
}
