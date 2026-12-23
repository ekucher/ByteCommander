namespace ByteCommander.Core.Vfs;

/// <summary>
/// З’єднання, чийому часу зміни вірити не завжди можна: перелік дає його приблизно або сервер після вивантаження ставить власний.
/// Різний час тоді ще не означає різні файли.
/// </summary>
interface IApproximateTime
{
    /// <param name="path">Каталог, про який ідеться: той самий сервер може поводитися по-різному.</param>
    bool IsTimeApproximate(string path);
}
