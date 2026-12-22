namespace ByteCommander.Services;

/// <summary>Швидкість за останні секунди: середня від початку не показала б ні паузи, ні зміненого обмеження.</summary>
public sealed class SpeedMeter
{
    static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
    readonly Queue<(TimeSpan At, long Total)> samples = new();

    public double BytesPerSecond { get; private set; }

    /// <param name="total">Скільки передано від початку операції.</param>
    public void Sample(long total, TimeSpan now)
    {
        samples.Enqueue((now, total));
        while (samples.Count > 2 && now - samples.Peek().At > Window) samples.Dequeue();
        var (at, first) = samples.Peek();
        double seconds = (now - at).TotalSeconds;
        BytesPerSecond = seconds < 0.5 ? 0 : (total - first) / seconds;
    }

    /// <summary>Почати відлік знову (після паузи).</summary>
    public void Reset()
    {
        samples.Clear();
        BytesPerSecond = 0;
    }
}
