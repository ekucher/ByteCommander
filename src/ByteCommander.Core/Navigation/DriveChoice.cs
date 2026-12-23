namespace ByteCommander.Core.Navigation;

/// <summary>Куди веде вибір диска в панелі.</summary>
public static class DriveChoice
{
    /// <summary>
    /// true — у каталог сусідньої панелі: вона на вибраному диску, а ця панель іще не в тому самому каталозі;
    /// false — у корінь диска. Шляхи порівнюються без урахування регістру; їхній вигляд зводить до спільного викликач.
    /// </summary>
    /// <param name="root">Корінь вибраного диска.</param>
    /// <param name="current">Каталог цієї панелі.</param>
    /// <param name="other">Каталог сусідньої панелі.</param>
    /// <param name="otherRoot">Корінь диска сусідньої панелі; null чи порожній — вона не на диску.</param>
    public static bool FollowsOther(string root, string current, string other, string? otherRoot) =>
        Same(otherRoot ?? "", root) && !Same(Bare(other), Bare(current));

    static string Bare(string path) => path.TrimEnd('\\', '/');

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
