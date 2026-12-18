using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ByteCommander.Platform.Windows;

/// <summary>Великі значки для кнопок панелей: з exe/dll/icl/ico за номером, для решти — значок оболонки.</summary>
public static class LargeIcons
{
    const int MaxSize = 256;

    static readonly ConcurrentDictionary<(string Path, int Index, int Size), Lazy<Task<ImageSource?>>> Cache = new();

    // Не більше кількох потоків водночас: на панелі бувають сотні кнопок.
    static readonly SemaphoreSlim Slots = new(4);

    static readonly HashSet<string> IconSources = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".icl", ".icl32", ".ico", ".cpl", ".scr" };

    /// <summary>
    /// Значок файлу <paramref name="path"/> розміром <paramref name="pixelSize"/> пікселів. <paramref name="index"/> —
    /// номер значка в бібліотеці, як у Total Commander («файл,номер»); від’ємний — ідентифікатор ресурсу.
    /// Для інших файлів із номером 0 і для тек — значок оболонки. null — значка немає або його не вдалося прочитати.
    /// </summary>
    public static Task<ImageSource?> LoadAsync(string path, int index, int pixelSize)
    {
        // Звичайні виклики Windows прочитали б сусідній файл — без крапки чи пробілу в кінці імені.
        if (string.IsNullOrWhiteSpace(path) || pixelSize <= 0 || ExactPath.NeedsExact(path))
            return Task.FromResult<ImageSource?>(null);
        var size = Math.Min(pixelSize, MaxSize);
        var key = (path.ToUpperInvariant(), index, size);
        return Cache.GetOrAdd(key, _ => new Lazy<Task<ImageSource?>>(() => LoadAndForgetFailureAsync(key, path, index, size))).Value;
    }

    // Невдачу не запам’ятовуємо: диск чи мережевий ресурс може з’явитися пізніше.
    static async Task<ImageSource?> LoadAndForgetFailureAsync((string, int, int) key, string path, int index, int size)
    {
        await Task.Yield();
        await Slots.WaitAsync().ConfigureAwait(false);
        try
        {
            var image = await OnStaAsync(() => Load(path, index, size)).ConfigureAwait(false);
            if (image == null) Cache.TryRemove(key, out _);
            return image;
        }
        finally
        {
            Slots.Release();
        }
    }

    /// <summary>Оболонка Windows (COM) вимагає STA-потоку.</summary>
    static Task<ImageSource?> OnStaAsync(Func<ImageSource?> load)
    {
        var result = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                result.SetResult(load());
            }
            catch (Exception)
            {
                result.SetResult(null); // пошкоджений файл чи сторонній обробник значків: кнопка лишиться без значка
            }
        })
        { IsBackground = true, Name = "LargeIcons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static BitmapSource? Load(string path, int index, int size)
    {
        path = Path.GetFullPath(path);
        // Явно заданий номер означає бібліотеку значків, хоч яке в неї розширення.
        if (File.Exists(path) && (index != 0 || IconSources.Contains(Path.GetExtension(path))))
        {
            // Програма без власних значків має значок оболонки; номер, якого в бібліотеці немає, — ні.
            return Extract(path, index, size) ?? (index == 0 ? ShellImage(path, size) : null);
        }
        return File.Exists(path) || Directory.Exists(path) ? ShellImage(path, size) : null;
    }

    static BitmapSource? Extract(string path, int index, int size)
    {
        var result = SHDefExtractIconW(path, index, 0, out var icon, IntPtr.Zero, (uint)size);
        if (icon == IntPtr.Zero) return null;
        try
        {
            if (result != 0) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    static BitmapSource? ShellImage(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null) return null;
        var bitmap = IntPtr.Zero;
        try
        {
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, SIIGBF_ICONONLY, out bitmap) != 0) return null;
            return FromBitmap(bitmap);
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            Marshal.ReleaseComObject(factory);
        }
    }

    // CreateBitmapSourceFromHBitmap губить прозорість, тому пікселі читаємо самі.
    static BitmapSource? FromBitmap(IntPtr bitmap)
    {
        if (GetObjectW(bitmap, Marshal.SizeOf<NativeBitmap>(), out var info) == 0 || info.Width <= 0 || info.Height == 0) return null;
        int width = info.Width, height = Math.Abs(info.Height), stride = width * 4;
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height, // рядки згори донизу
            Planes = 1,
            BitCount = 32,
        };
        var pixels = new byte[stride * height];
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return null;
        try
        {
            if (GetDIBits(dc, bitmap, 0, (uint)height, pixels, ref header, 0) == 0) return null;
        }
        finally
        {
            DeleteDC(dc);
        }
        var format = PixelFormats.Bgr32;
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) { format = PixelFormats.Pbgra32; break; }
        var image = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);
        image.Freeze();
        return image;
    }

    const int SIIGBF_ICONONLY = 0x4;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHDefExtractIconW(string file, int index, uint flags, out IntPtr largeIcon, IntPtr smallIcon, uint size);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItemImageFactory? factory);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll")]
    static extern int GetObjectW(IntPtr handle, int size, out NativeBitmap info);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    [DllImport("gdi32.dll")]
    static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
}
