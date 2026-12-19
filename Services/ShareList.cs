using ByteCommander.Models;
using ByteCommander.Platform.Windows;

namespace ByteCommander.Services;

/// <summary>Вміст кореня сервера «\\nas»: його шари як каталоги. Лише для читання й переходу всередину.</summary>
public static class ShareList
{
    /// <summary>Блокує потік, доки сервер не відповість; помилки — <see cref="System.ComponentModel.Win32Exception"/>.</summary>
    public static List<FileItem> Load(string server, bool includeHidden) =>
        UncPath.VisibleShares(NetworkShares.Enumerate(server), includeHidden)
            .Select(name => new FileItem
            {
                Name = name,
                FullPath = $@"\\{server}\{name}",
                IsDirectory = true,
                Icon = ShellIcons.Get("", true),
            })
            .ToList();
}
