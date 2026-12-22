using ByteCommander.Core.Operations;

namespace ByteCommander.Services;

/// <summary>Параметри копіювання, які запам’ятовуються між операціями й запусками (ADR-0027).</summary>
public sealed class TransferSettings
{
    /// <summary>Скільки файлів передавати одночасно.</summary>
    public int Threads { get; set; } = 1;
    /// <summary>Обмеження швидкості, КБ/с; 0 — немає.</summary>
    public long SpeedLimitKb { get; set; }
    /// <summary>Лишати недопередані файли, щоб продовжити з того самого місця.</summary>
    public bool KeepPartial { get; set; } = true;

    public void ApplyTo(TransferControl control)
    {
        control.Threads = Threads;
        // Число з виправленого руками файлу не повинно переповнитися.
        control.BytesPerSecond = Math.Clamp(SpeedLimitKb, 0, long.MaxValue / 1024) * 1024;
        control.KeepPartial = KeepPartial;
    }
}

/// <summary>Параметри копіювання разом зі способом їх зберегти.</summary>
public sealed record TransferPreferences(TransferSettings Values, Action Save);
