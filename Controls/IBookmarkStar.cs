namespace ByteCommander.Controls;

/// <summary>Зірочка швидких каталогів у панелі; окремо від розмітки, щоб логіку можна було перевірити без вікна.</summary>
interface IBookmarkStar
{
    /// <summary>Чи є каталог серед швидких.</summary>
    Func<string, bool> IsBookmarked { get; set; }

    /// <summary>Натиснуто зірочку: додати цей каталог до швидких або прибрати.</summary>
    event Action<string>? BookmarkToggled;

    /// <summary>Перемалювати: перелік міг змінитися.</summary>
    void UpdateStar();
}
