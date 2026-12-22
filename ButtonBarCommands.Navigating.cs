using ByteCommander.Core.ButtonBars;

namespace ByteCommander;

sealed partial class ButtonBarCommands
{
    /// <summary>Чи підставляє кнопка каталог іншої панелі (%T). Диск не читається.</summary>
    internal static bool UsesOtherPanel(BarButton button, ButtonBarSet set, string[]? dropped)
    {
        const string Mark = "\u0001";
        return ButtonCommand.Build(button, set, new PanelContext("", null, [], Mark), dropped, Lookup, static _ => false).Arguments.Contains(Mark);
    }
}
