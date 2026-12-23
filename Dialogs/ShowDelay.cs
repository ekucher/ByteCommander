namespace ByteCommander.Dialogs;

/// <summary>
/// Коли показати вікно прогресу: операція триває довше ~0,4 с і користувача ні про що не питають. Вікно, показане
/// під час запитання (наприклад, про конфлікт імен), лягло б поверх нього, і копіювання виглядало б завислим.
/// </summary>
internal sealed class ShowDelay
{
    static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(400);

    TimeSpan from;

    /// <param name="asking">Відкрито модальний діалог; після відповіді відлік починається знову.</param>
    public bool IsOver(TimeSpan now, bool asking)
    {
        if (asking) from = now;
        return now - from > Delay;
    }
}
