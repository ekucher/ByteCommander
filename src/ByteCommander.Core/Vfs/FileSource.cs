namespace ByteCommander.Core.Vfs;

/// <summary>
/// Джерело для обходу дерева файлів — пошуку чи порівняння (ADR-0028): читання плюс правила, за якими з імен складаються
/// шляхи і як їх показати. Шлях — повний, у власному записі джерела; введений користувачем спершу нормалізує застосунок.
/// Винятки читання доходять без змін, див. <see cref="IFileReader"/>.
/// </summary>
public sealed class FileSource : IAsyncDisposable
{
    readonly IFileReader reader;
    readonly Func<string, CancellationToken, Task<Stream>> openRead;
    readonly Func<string, string, string> combine;
    readonly Func<string, string> display;
    readonly RemoteTreeReader? connection;

    /// <summary>
    /// Читання йде з сервера: вміст файлу — ціле завантаження, а втрату зв’язку видно з <see cref="ConnectionLostException"/>,
    /// тож будь-яка інша помилка стосується лише свого шляху.
    /// </summary>
    public bool IsRemote => connection != null;

    /// <summary>
    /// Час зміни приблизний, тож різний час не доводить, що файли різні. Для сервера відомо після першого
    /// <see cref="ListAsync"/>; на дисках час завжди точний.
    /// </summary>
    public bool TimeIsApproximate => connection?.TimeIsApproximate == true;

    FileSource(IFileReader reader, Func<string, CancellationToken, Task<Stream>> openRead, Func<string, string, string> combine,
        Func<string, string> display, RemoteTreeReader? connection = null) =>
        (this.reader, this.openRead, this.combine, this.display, this.connection) = (reader, openRead, combine, display, connection);

    /// <summary>Диски цього комп’ютера й мережеві шари. Модулі Core локальне джерело самі не створюють (AR-14), тому все приходить ззовні.</summary>
    /// <param name="reader">Перелік і відомості.</param>
    /// <param name="openRead">Відкриває файл на читання «на вимогу»: в <see cref="IFileReader"/> такого потоку немає.</param>
    /// <param name="display">Шлях джерела у вигляді для показу.</param>
    public static FileSource Local(IFileReader reader, Func<string, CancellationToken, Task<Stream>> openRead, Func<string, string> display) =>
        new(reader, openRead, Path.Join, display);

    /// <summary>
    /// Сервер — на один обхід, з власним з’єднанням, яке відкривається з першим читанням і повертається в
    /// <see cref="DisposeAsync"/>. Коли читати далі нема з чого, — <see cref="ConnectionLostException"/>.
    /// </summary>
    /// <param name="server">Сервер; шляхи джерела — від «/», каталог звідси не береться.</param>
    /// <param name="maxFileSize">Вміст завантажується в пам’ять; більший файл не читається (<see cref="IOException"/>).</param>
    public static FileSource Remote(ConnectionManager connections, VfsPath server, long maxFileSize) =>
        Remote(connections, server, maxFileSize, TimeSpan.FromSeconds(1));

    /// <param name="pause">Див. <see cref="RemoteTreeReader"/>.</param>
    internal static FileSource Remote(ConnectionManager connections, VfsPath server, long maxFileSize, TimeSpan pause)
    {
        var reader = new RemoteTreeReader(connections, server, maxFileSize, pause);
        return new(reader, reader.OpenReadAsync, (directory, name) => directory.TrimEnd('/') + "/" + name.TrimStart('/'), path => server.Endpoint + path, reader);
    }

    /// <summary>Скільки байтів вмісту передано мережею; для дисків — 0.</summary>
    internal long Received => connection?.Received ?? 0;

    /// <summary>
    /// Шлях до <paramref name="name"/> у каталозі. Ім’я на зразок «f:x» чи «\x» каталогу не скасовує, на відміну від
    /// <see cref="Path.Combine(string, string)"/>; годиться й відносний шлях із кількох частин.
    /// </summary>
    public string Combine(string directory, string name) => combine(directory, name);

    /// <summary>Шлях для показу. Читати за ним не можна: у ньому вже немає префікса точного шляху.</summary>
    public string Display(string path) => display(path);

    /// <inheritdoc cref="IFileReader.ListAsync"/>
    public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct) => reader.ListAsync(path, ct);

    /// <inheritdoc cref="IFileReader.StatAsync"/>
    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct) => reader.StatAsync(path, ct);

    /// <summary>Вміст файлу; споживач бере стільки, скільки йому треба, і сам закриває потік.</summary>
    public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => openRead(path, ct);

    /// <inheritdoc cref="RemoteTreeReader.HashAsync"/>
    internal Task<string?> RemoteHashAsync(string path, CancellationToken ct) => connection!.HashAsync(path, ct);

    /// <inheritdoc cref="RemoteTreeReader.MatchesAsync"/>
    internal Task<bool> RemoteMatchesAsync(string path, FileSource other, string otherPath, Action<int> count, CancellationToken ct) =>
        connection!.MatchesAsync(path, token => other.OpenReadAsync(otherPath, token), count, ct);

    /// <summary>Повертає з’єднання із сервером; локальному джерелу закривати нічого.</summary>
    public ValueTask DisposeAsync() => connection?.DisposeAsync() ?? ValueTask.CompletedTask;
}
