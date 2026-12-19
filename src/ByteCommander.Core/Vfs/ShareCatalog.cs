namespace ByteCommander.Core.Vfs;

/// <summary>
/// Збережені SMB-підключення: додавання, зміна й видалення разом із паролем у сховищі. На один шлях — один профіль.
/// </summary>
public sealed class ShareCatalog(IList<ShareProfile> profiles, IRemoteSecretStore secrets, Action changed)
{
    /// <summary>Паролі, введені без «Запам’ятати»: лише на цей запуск.</summary>
    readonly Dictionary<string, string> session = new(StringComparer.Ordinal);
    readonly object gate = new();

    public IReadOnlyList<ShareProfile> Items
    {
        get
        {
            lock (gate) return profiles.ToList();
        }
    }

    /// <summary>UNC-шлях у єдиному вигляді: зворотні скісні, без кінцевої.</summary>
    /// <exception cref="FormatException">Це не мережевий шлях.</exception>
    public static string Normalize(string path)
    {
        var p = path.Trim().Trim('"').Replace('/', '\\');
        var parts = p.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (!p.StartsWith(@"\\", StringComparison.Ordinal) || parts.Length == 0 || parts[0] is "?" or "."
            || parts.Any(part => part is ".." || part.Any(char.IsControl)))
            throw new FormatException(@"Вкажіть мережевий шлях на зразок \\сервер\шара.");
        return @"\\" + string.Join('\\', parts);
    }

    /// <param name="original">Профіль, який змінюють; null — новий.</param>
    /// <returns>Чому <paramref name="profile"/> не можна зберегти; null — можна.</returns>
    public string? Check(ShareProfile? original, ShareProfile profile)
    {
        string path;
        try
        {
            path = Normalize(profile.Path);
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
        var name = profile.Name.Length > 0 ? profile.Name : path;
        foreach (var other in Items)
        {
            if (ReferenceEquals(other, original)) continue;
            if (SamePath(other.Path, path)) return $"Підключення «{other.Name}» уже веде на цей шлях. Змініть його.";
            if (string.Equals(other.Name, name, StringComparison.CurrentCultureIgnoreCase))
                return $"Підключення з назвою «{name}» уже є.";
        }
        return null;
    }

    /// <param name="password">Пароль, який треба запам’ятати; null — збережений не змінюється.</param>
    /// <exception cref="InvalidOperationException">Профіль не пройшов <see cref="Check"/>.</exception>
    public void Save(ShareProfile? original, ShareProfile profile, string? password)
    {
        if (Check(original, profile) is { } error) throw new InvalidOperationException(error);
        profile.Path = Normalize(profile.Path);
        if (profile.Name.Length == 0) profile.Name = profile.Path;
        bool moved;
        lock (gate)
        {
            int index = original == null ? -1 : profiles.IndexOf(original);
            // Пароль належав іншому шляху чи користувачу — на новий його не надсилаємо.
            moved = index >= 0 && (!SamePath(original!.Path, profile.Path) || original.User != profile.User);
            if (index < 0) profiles.Add(profile);
            else profiles[index] = profile;
            if (moved) session.Remove(SecretKey(original!.Path));
            // Новий збережений пароль замінює введений раніше лише на цей запуск.
            if (password != null) session.Remove(SecretKey(profile.Path));
        }
        changed();
        if (moved) secrets.Delete(SecretKey(original!.Path));
        if (password != null) secrets.Write(SecretKey(profile.Path), password);
    }

    /// <summary>Пароль лише на цей запуск (поле «Запам’ятати» вимкнено).</summary>
    public void UseOnce(ShareProfile profile, string password)
    {
        lock (gate) session[SecretKey(Normalize(profile.Path))] = password;
    }

    public void Remove(ShareProfile profile)
    {
        lock (gate)
        {
            if (!profiles.Remove(profile)) return;
            session.Remove(SecretKey(profile.Path));
        }
        changed();
        secrets.Delete(SecretKey(profile.Path));
    }

    /// <summary>
    /// Облікові дані для <paramref name="path"/>: профіль тієї самої шари (найближчий за шляхом), інакше профіль
    /// всього сервера. null — відповідного профілю з паролем немає.
    /// </summary>
    public ShareCredential? CredentialFor(string path)
    {
        string[] target;
        try
        {
            target = Parts(Normalize(path));
        }
        catch (FormatException)
        {
            return null;
        }

        var match = Items
            .Select(profile => (profile, parts: PartsOrEmpty(profile.Path)))
            .Where(x => x.parts.Length > 0 && Same(x.parts[0], target[0])
                        && (x.parts.Length == 1 || (target.Length > 1 && Same(x.parts[1], target[1]))))
            .OrderByDescending(x => x.parts.Length == 1 ? 0 : 1)
            .ThenByDescending(x => x.parts.TakeWhile((part, i) => i < target.Length && Same(part, target[i])).Count())
            .Select(x => x.profile)
            .FirstOrDefault();
        if (match == null) return null;

        var key = SecretKey(match.Path);
        string? password;
        lock (gate) password = session.GetValueOrDefault(key);
        password ??= secrets.Read(key);
        return password == null ? null : new ShareCredential(match.User, password);
    }

    static string SecretKey(string path) => "ByteCommander:smb:" + path.ToLowerInvariant();

    static string[] Parts(string normalized) => normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);

    static string[] PartsOrEmpty(string path)
    {
        try
        {
            return Parts(Normalize(path));
        }
        catch (FormatException)
        {
            return []; // зіпсований вручну запис у settings.json
        }
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool SamePath(string a, string b) => PartsOrEmpty(a).SequenceEqual(PartsOrEmpty(b), StringComparer.OrdinalIgnoreCase);
}
