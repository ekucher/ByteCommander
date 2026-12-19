namespace ByteCommander.Core.Vfs;

/// <summary>
/// Збережені підключення (менеджер підключень): додавання, зміна й видалення разом із паролем у сховищі.
/// Сервер (протокол, адреса, порт, користувач) має не більше одного профілю: за ним профіль і пароль
/// знаходяться для шляху в панелі.
/// </summary>
public sealed class ConnectionCatalog(
    IList<ConnectionProfile> profiles,
    IRemoteSecretStore secrets,
    ConnectionManager connections,
    Action changed)
{
    public IReadOnlyList<ConnectionProfile> Items => profiles.ToList();

    /// <summary>Збережені SMB-шари: той самий менеджер підключень, окремий список у налаштуваннях.</summary>
    /// <summary>Файл прийнятих сертифікатів — для входу в Nextcloud із вікна підключення.</summary>
    public string CertificateTrustFile { get; init; } = "";

    public ShareCatalog? Shares { get; init; }

    /// <param name="original">Профіль, який змінюють; null — новий.</param>
    /// <returns>Чому <paramref name="profile"/> не можна зберегти; null — можна.</returns>
    public string? Check(ConnectionProfile? original, ConnectionProfile profile)
    {
        try
        {
            profile.ToPath();
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
        if (profile.Auth == RemoteAuth.KeyFile && profile.KeyPath.Length == 0) return "Вкажіть файл ключа.";
        var name = NameOf(profile);
        foreach (var other in profiles)
        {
            if (ReferenceEquals(other, original)) continue;
            if (SameServer(other, profile))
                return $"Підключення «{other.Name}» уже веде на цей сервер з тим самим користувачем. Змініть його.";
            if (string.Equals(other.Name, name, StringComparison.CurrentCultureIgnoreCase))
                return $"Підключення з назвою «{name}» уже є.";
        }
        return null;
    }

    /// <param name="password">Пароль, який треба запам’ятати; null — збережений не змінюється.</param>
    /// <exception cref="InvalidOperationException">Профіль не пройшов <see cref="Check"/>.</exception>
    public void Save(ConnectionProfile? original, ConnectionProfile profile, string? password)
    {
        if (Check(original, profile) is { } error) throw new InvalidOperationException(error);
        profile.Name = NameOf(profile);
        int index = original == null ? -1 : profiles.IndexOf(original);
        if (index < 0) profiles.Add(profile);
        else profiles[index] = profile;
        changed();

        if (original != null && index >= 0)
        {
            connections.Disconnect(original.ToPath());
            if (!SameServer(original, profile) || profile.Auth != RemoteAuth.Password) Forget(original);
        }
        connections.Disconnect(profile.ToPath());
        if (password != null && profile.Auth == RemoteAuth.Password) secrets.Write(SecretKey(profile), password);
    }

    public void Remove(ConnectionProfile profile)
    {
        if (!profiles.Remove(profile)) return;
        changed();
        connections.Disconnect(profile.ToPath());
        Forget(profile);
    }

    // Пароль лишається, поки на цей сервер посилається інший профіль (можливо в старому settings.json).
    void Forget(ConnectionProfile profile)
    {
        if (profiles.Any(p => SameServer(p, profile) && p.Auth == RemoteAuth.Password)) return;
        secrets.Delete(SecretKey(profile));
    }

    static string NameOf(ConnectionProfile profile) =>
        profile.Name.Length > 0 ? profile.Name : profile.ToPath().Endpoint;

    static string SecretKey(ConnectionProfile profile) => ConnectionManager.SecretKey(profile.ToPath());

    static bool SameServer(ConnectionProfile a, ConnectionProfile b) =>
        a.Protocol == b.Protocol && a.Port == b.Port && a.User == b.User
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase);
}
