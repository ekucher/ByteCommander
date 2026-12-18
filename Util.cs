using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ByteCommander.Core.Common;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;

namespace ByteCommander;

public static class Util
{
    public static string FormatSize(long bytes) => SizeFormat.FormatSize(bytes);

    public static string Plural(long n, string one, string few, string many) => SizeFormat.Plural(n, one, few, many);

    public static string Count(long n, string one, string few, string many) => SizeFormat.Count(n, one, few, many);

    public static string Describe(IReadOnlyList<string> names) => SizeFormat.Describe(names);

    public static bool NeedsExact(string path) => ExactPath.NeedsExact(path);

    public static string Exact(string path) => ExactPath.Exact(path);

    public static string Plain(string path) => ExactPath.Plain(path);

    /// <summary>Той самий елемент переліку, але з точним шляхом (див. <see cref="Exact(string)"/>).</summary>
    public static FileSystemInfo Exact(FileSystemInfo item)
    {
        var path = Exact(item.FullName);
        if (path == item.FullName) return item;
        return item is DirectoryInfo ? new DirectoryInfo(path) : new FileInfo(path);
    }

    public static string NormalizeDir(string path) => ExactPath.NormalizeDir(path);

    public static bool PathEquals(string a, string b) => ExactPath.PathEquals(a, b);

    public static bool IsSubPathOf(string child, string parent) => ExactPath.IsSubPathOf(child, parent);

    public static bool SameVolume(string a, string b) => ExactPath.SameVolume(a, b);

    /// <summary>Екранування підкреслень, щоб WPF не робив із них клавіші доступу.</summary>
    public static string EscapeAccess(string s) => s.Replace("_", "__");

    public static string[] SplitMasks(string s) => NameMask.SplitMasks(s);

    public static bool MatchAny(string[] masks, string name) => NameMask.MatchAny(masks, name);

    /// <summary>Рекурсивний обхід (див. <see cref="SharedFile.DeepScan"/>).</summary>
    public static readonly EnumerationOptions DeepScan = SharedFile.DeepScan;

    public static IEnumerable<FileInfo> ScanFiles(string dir, CancellationToken ct = default) => SharedFile.ScanFiles(dir, ct);

    public static long DirectorySize(string path, CancellationToken ct = default) => SharedFile.DirectorySize(path, ct);

    public static FileStream OpenShared(string path, FileOptions options = FileOptions.None) => SharedFile.OpenShared(path, options);

    public static bool FilesEqual(string a, string b, CancellationToken ct = default) => SharedFile.FilesEqual(a, b, ct);

    public static long? FirstDifference(string a, string b, CancellationToken ct = default) => SharedFile.FirstDifference(a, b, ct);

    public static Microsoft.Win32.SafeHandles.SafeFileHandle OpenSharedHandle(string path) => SharedFile.OpenSharedHandle(path);

    public static void WriteViaTemp(string dst, Action<string> write, bool keepDestinationMetadata = false) =>
        AtomicWrite.WriteViaTemp(dst, write, keepDestinationMetadata);

    public static void ClearReadOnly(string path) => AtomicWrite.ClearReadOnly(path);

    public static void WithoutReadOnly(string path, Action action) => AtomicWrite.WithoutReadOnly(path, action);

    public static void TryDelete(string path) => AtomicWrite.TryDelete(path);

    public static string AsDirTarget(string path) => ExactPath.AsDirTarget(path);

    public static void ShellOpen(string path, string? workDir = null)
    {
        if (NeedsExact(path))
        {
            // Оболонка Windows відкрила б (чи запустила) інший файл — з тим самим ім’ям без крапки.
            Dialogs.Error(null, $"«{Path.GetFileName(path)}»: файли з крапкою чи пробілом у кінці імені не можна відкрити "
                                + "програмою Windows. Перейменуйте файл (F2).");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = workDir ?? Path.GetDirectoryName(path) ?? "",
            });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1155) // немає асоціації
        {
            Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}"));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) // скасовано користувачем
        {
        }
    }

    /// <summary>Тло й текст вікна через посилання на ресурси — вікно перефарбовується при зміні теми.</summary>
    public static void ApplyWindowTheme(Window w)
    {
        w.SetResourceReference(Control.BackgroundProperty, ThemeKeys.BgBrush);
        w.SetResourceReference(Control.ForegroundProperty, ThemeKeys.TextBrush);
        ApplyUiFont(w);
    }

    /// <summary>Шрифт інтерфейсу застосунку (як у головному вікні).</summary>
    public static void ApplyUiFont(Control c)
    {
        c.FontFamily = Resource<FontFamily>(StyleKeys.UiFont);
        c.FontSize = 13;
    }

    /// <summary>Ресурс застосунку за ключем (див. <see cref="ThemeKeys"/>, <see cref="StyleKeys"/>).</summary>
    public static T Resource<T>(string key) => (T)Application.Current.FindResource(key);

    public static FontFamily IconFont => Resource<FontFamily>(StyleKeys.IconFont);

    public static TextBlock Glyph(string glyph, double size = 14) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static MenuItem MakeMenuItem(string glyph, string header, string? gesture, Action action, bool enabled = true)
    {
        var mi = new MenuItem
        {
            Header = header,
            InputGestureText = gesture ?? "",
            IsEnabled = enabled,
            Icon = Glyph(glyph),
        };
        mi.Click += (_, _) => action();
        return mi;
    }
}
