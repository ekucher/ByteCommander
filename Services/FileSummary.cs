using ByteCommander.Core.Common;

namespace ByteCommander.Services;

/// <summary>Короткий опис файла для діалогів: «розмір,  дата зміни».</summary>
internal static class FileSummary
{
    /// <returns>Рядок «розмір,  дд.ММ.рррр гг:хх:сс»; порожній, якщо файла немає або його не вдалося прочитати.</returns>
    public static string Describe(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? $"{SizeFormat.FormatSize(fi.Length)},  {fi.LastWriteTime:dd.MM.yyyy HH:mm:ss}" : "";
        }
        catch
        {
            return "";
        }
    }
}
