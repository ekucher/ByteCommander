namespace ByteCommander.Core.Vfs;

/// <summary>
/// Заміна файлу урвалася посередині, і попередній вміст лишився під резервним іменем. Його видно лише з тексту помилки, тож
/// цей текст доходить до користувача без змін, хоч би що було причиною.
/// </summary>
sealed class ReplaceFailedException(string target, string backup, Exception restoring, Exception inner)
    : IOException($"{target}: заміна не вдалася, попередній файл лишився як {backup}. {restoring.Message}", inner);
