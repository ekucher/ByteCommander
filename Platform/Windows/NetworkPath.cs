namespace ByteCommander.Platform.Windows;

/// <summary>Чи веде шлях за мережу; відповідь не потребує звернення до сервера.</summary>
public static class NetworkPath
{
    /// <summary>UNC або буква підключеного мережевого диска (її тип відомий системі).</summary>
    public static bool IsNetwork(string path)
    {
        var plain = ExactPath.Plain(path);
        if (UncPath.IsUnc(plain)) return true;
        return plain is [var letter, ':', ..] && char.IsAsciiLetter(letter) && new DriveInfo(plain[..2]).DriveType == DriveType.Network;
    }
}
