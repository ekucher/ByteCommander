namespace ByteCommander.Core.Vfs;

/// <summary>
/// Джерело для обходу дерева файлів — пошуку чи порівняння (ADR-0028): читання плюс правила, за якими з імен складаються
/// шляхи і як їх показати. Шлях — повний, у власному записі джерела; введений користувачем спершу нормалізує застосунок.
/// Винятки читання доходять без змін, див. <see cref="IFileReader"/>.
/// </summary>
public sealed class FileSource
{
    readonly IFileReader reader;
    readonly Func<string, CancellationToken, Task<Stream>> openRead;
    readonly Func<string, string, string> combine;
    readonly Func<string, string> display;

    FileSource(IFileReader reader, Func<string, CancellationToken, Task<Stream>> openRead, Func<string, string, string> combine, Func<string, string> display) =>
        (this.reader, this.openRead, this.combine, this.display) = (reader, openRead, combine, display);

    /// <summary>Диски цього комп’ютера й мережеві шари. Модулі Core локальне джерело самі не створюють (AR-14), тому все приходить ззовні.</summary>
    /// <param name="reader">Перелік і відомості.</param>
    /// <param name="openRead">Відкриває файл на читання «на вимогу»: в <see cref="IFileReader"/> такого потоку немає.</param>
    /// <param name="display">Шлях джерела у вигляді для показу.</param>
    public static FileSource Local(IFileReader reader, Func<string, CancellationToken, Task<Stream>> openRead, Func<string, string> display) =>
        new(reader, openRead, Path.Join, display);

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
}
