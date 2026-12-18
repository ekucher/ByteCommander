using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ByteCommander.Core.Common;
using ByteCommander.Platform.Windows;
using ByteCommander.Services;
using ByteCommander.Themes;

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
    public static string EscapeAccess(string s) => UiKit.EscapeAccess(s);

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

    public static void ShellOpen(string path, string? workDir = null) => ShellLauncher.ShellOpen(path, workDir);

    public static void ApplyWindowTheme(Window w) => UiKit.ApplyWindowTheme(w);

    public static void ApplyUiFont(Control c) => UiKit.ApplyUiFont(c);

    public static T Resource<T>(string key) => UiKit.Resource<T>(key);

    public static FontFamily IconFont => UiKit.IconFont;

    public static TextBlock Glyph(string glyph, double size = 14) => UiKit.Glyph(glyph, size);

    public static MenuItem MakeMenuItem(string glyph, string header, string? gesture, Action action, bool enabled = true) =>
        UiKit.MakeMenuItem(glyph, header, gesture, action, enabled);
}
