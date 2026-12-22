using System.Windows.Controls;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander.Controls;

/// <summary>Іконка диска в елементі <see cref="Image"/>: одразу стандартна за типом, власна — коли диск відповість.</summary>
static class DriveImage
{
    /// <summary>Показує диск <paramref name="root"/>; відповідь диска, показаного раніше в тому самому елементі, відкидається.</summary>
    public static void Show(Image image, string root, DriveType type, OwnIconLoader? loader = null)
    {
        var common = ShellIcons.GetDrive(type);
        if (type == DriveType.Network)
        {
            (image.Tag, image.Source) = (null, common);
            return;
        }
        OwnIcon? own = null;
        own = new OwnIcon(root, () =>
        {
            if (ReferenceEquals(image.Tag, own)) image.Source = own!.Image;
        }, loader ?? OwnIconLoader.Shared);
        image.Tag = own;
        image.Source = own.Image ?? common;
    }

    /// <summary>Прибирає іконку (сервер, а не диск).</summary>
    public static void Clear(Image image) => (image.Tag, image.Source) = (null, null);
}
