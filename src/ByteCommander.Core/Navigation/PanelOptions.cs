namespace ByteCommander.Core.Navigation;

/// <summary>Параметри відображення, спільні для обох панелей вікна. Один екземпляр на вікно.</summary>
public sealed class PanelOptions
{
    bool showHidden;

    /// <summary>Показувати приховані й системні файли. Фільтр застосовує читання каталогу, не <see cref="PanelView{T}"/>.</summary>
    public bool ShowHidden
    {
        get => showHidden;
        set
        {
            if (showHidden == value) return;
            showHidden = value;
            Changed?.Invoke();
        }
    }

    public event Action? Changed;
}
