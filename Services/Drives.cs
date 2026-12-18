using ByteCommander.Core.Common;

namespace ByteCommander.Services;

/// <summary>Запис про диск для меню дисків: корінь, підпис і (для готового диска) «вільно з усього».</summary>
public readonly record struct DriveEntry(string Root, string Label, string Extra);

/// <summary>
/// Відомості про диски й типові місця для UI. Виклики синхронні (асинхронність — G4);
/// тимчасовий адаптер до майбутнього Vfs.Local (G5).
/// </summary>
public static class Drives
{
    /// <summary>Підпис тому, вільне місце й розмір диска, на якому лежить <paramref name="path"/>; null, якщо дізнатися не вдалося.</summary>
    public static (string Label, long Free, long Total)? Free(string path)
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(path)!);
            return (d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Корені всіх дисків системи («C:\»…), без опитування стану тому.</summary>
    public static IReadOnlyList<string> Roots() => DriveInfo.GetDrives().Select(d => d.Name).ToList();

    /// <summary>Усі диски системи; для неготового чи недоступного диска підпис містить лише тип (і «не готовий»).</summary>
    public static IReadOnlyList<DriveEntry> List()
    {
        var result = new List<DriveEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            string label, extra = "";
            try
            {
                if (d.IsReady)
                {
                    label = string.IsNullOrEmpty(d.VolumeLabel) ? TypeName(d.DriveType) : d.VolumeLabel;
                    extra = $"{SizeFormat.FormatSize(d.AvailableFreeSpace)} з {SizeFormat.FormatSize(d.TotalSize)}";
                }
                else label = TypeName(d.DriveType) + " — не готовий";
            }
            catch
            {
                label = TypeName(d.DriveType);
            }
            result.Add(new DriveEntry(d.Name, label, extra));
        }
        return result;
    }

    /// <summary>Типові місця (домашній каталог, стіл, документи…), що існують на диску, у фіксованому порядку.</summary>
    public static IReadOnlyList<(string Glyph, string Title, string Path)> Places()
    {
        var result = new List<(string Glyph, string Title, string Path)>();
        void Add(string glyph, string title, string? path)
        {
            if (string.IsNullOrEmpty(path) || !LocalPaths.DirectoryExists(path)) return;
            result.Add((glyph, title, path));
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("", "Домашній каталог", home);
        Add("", "Робочий стіл", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("", "Документи", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("", "Завантаження", Path.Combine(home, "Downloads"));
        Add("", "Зображення", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add("", "OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
        Add("", "Тимчасові файли", Path.GetTempPath());
        return result;
    }

    public static string TypeName(DriveType t) => t switch
    {
        DriveType.Fixed => "Локальний диск",
        DriveType.Removable => "Знімний диск",
        DriveType.Network => "Мережевий диск",
        DriveType.CDRom => "Оптичний привід",
        DriveType.Ram => "RAM-диск",
        _ => "Диск",
    };
}