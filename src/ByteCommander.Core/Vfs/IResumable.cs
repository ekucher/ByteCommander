namespace ByteCommander.Core.Vfs;

/// <summary>Необов’язкова можливість провайдера: завантажити файл не з початку (ADR-0027).</summary>
public interface IResumableDownload
{
    /// <param name="destination">Потік, у якому вже є перші <paramref name="offset"/> байтів; позиція — в їх кінці.</param>
    /// <exception cref="NotSupportedException">Цей сервер так не вміє; у <paramref name="destination"/> нічого не записано.</exception>
    Task DownloadFromAsync(string path, long offset, Stream destination, CancellationToken ct);
}

/// <summary>Необов’язкова можливість провайдера: дописати частково вивантажений файл (ADR-0027).</summary>
public interface IResumableUpload
{
    /// <param name="source">Увесь файл; потрібне місце в ньому провайдер знаходить сам.</param>
    /// <param name="offset">
    /// Поточний розмір файлу на сервері; це початок <paramref name="source"/>, можливо весь. Якщо провайдер пише не підряд,
    /// кінець перерваного запису він має перевірити чи переписати сам.
    /// </param>
    Task AppendAsync(Stream source, string path, long offset, CancellationToken ct);
}
