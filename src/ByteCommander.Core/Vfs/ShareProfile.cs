namespace ByteCommander.Core.Vfs;

/// <summary>
/// Збережене підключення до SMB-шари (ADR-0024). Окремо від <see cref="ConnectionProfile"/>: шару відкриває
/// клієнт Windows за UNC-шляхом, а старіші версії застосунку просто не бачать цього списку в settings.json.
/// Пароля тут немає — він у сховищі секретів.
/// </summary>
public sealed class ShareProfile
{
    public string Name { get; set; } = "";
    /// <summary>UNC-шлях: <c>\\сервер</c>, <c>\\сервер\шара</c> чи тека всередині шари.</summary>
    public string Path { get; set; } = "";
    /// <summary>Ім’я користувача (можна з доменом); порожнє — поточний обліковий запис Windows.</summary>
    public string User { get; set; } = "";
}

/// <summary>Облікові дані для входу на шару без вікна Windows.</summary>
public sealed record ShareCredential(string User, string Password)
{
    /// <summary>Пароль не повинен потрапити в журнал чи повідомлення через текстове подання.</summary>
    public override string ToString() => $"ShareCredential {{ User = {User} }}";
}
