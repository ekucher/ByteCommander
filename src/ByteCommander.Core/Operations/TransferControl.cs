using System.Diagnostics;

namespace ByteCommander.Core.Operations;

/// <summary>
/// Керування передаванням на ходу: пауза, обмеження швидкості, кількість потоків. Змінює UI, читають робочі потоки.
/// Обмеження швидкості спільне для всіх потоків операції.
/// </summary>
public sealed class TransferControl
{
    public const int MaxThreads = 16;

    /// <summary>Довше не спимо: нове обмеження чи пауза мають подіяти одразу.</summary>
    static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(100);

    readonly Lock gate = new();
    TaskCompletionSource? pause;
    long limit;
    int threads = 1;
    volatile bool keepPartial = true;

    /// <summary>Передані байти, за які ще «не минув час»; від’ємне — невеликий запас на неточність таймера.</summary>
    double debt;
    long settledAt = Stopwatch.GetTimestamp();

    public bool Paused
    {
        get { lock (gate) return pause != null; }
        set
        {
            TaskCompletionSource? resumed = null;
            lock (gate)
            {
                if (value == (pause != null)) return;
                if (value) pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
                else (resumed, pause) = (pause, null);
            }
            resumed?.SetResult();
        }
    }

    /// <summary>Обмеження швидкості; 0 — немає.</summary>
    public long BytesPerSecond
    {
        get { lock (gate) return limit; }
        set
        {
            lock (gate)
            {
                Settle();
                limit = Math.Max(0, value);
                if (limit == 0) debt = 0;
            }
        }
    }

    /// <summary>Скільки файлів передавати одночасно: від 1 до <see cref="MaxThreads"/>.</summary>
    public int Threads
    {
        get { lock (gate) return threads; }
        set { lock (gate) threads = Math.Clamp(value, 1, MaxThreads); }
    }

    /// <summary>Чи лишати недопередане після скасування або збою, щоб згодом продовжити.</summary>
    public bool KeepPartial { get => keepPartial; set => keepPartial = value; }

    /// <summary>Розмір порції: з обмеженням швидкості — менший, щоб передавання йшло рівно.</summary>
    public int Chunk(int max)
    {
        lock (gate) return limit == 0 ? max : (int)Math.Clamp(limit / 8, Math.Min(4096, max), max);
    }

    /// <summary>Враховує передані байти в обмеженні швидкості; чекає вже <see cref="Wait"/>.</summary>
    public void Spend(int bytes)
    {
        lock (gate)
        {
            Settle();
            if (limit > 0) debt += bytes;
        }
    }

    /// <summary>Чекає кінця паузи й обмеження швидкості.</summary>
    /// <exception cref="OperationCanceledException">Скасовано, зокрема під час паузи.</exception>
    public void Wait(CancellationToken ct)
    {
        while (Obstacle() is var (resumed, delay))
        {
            if (resumed != null) resumed.Wait(ct);
            else ct.WaitHandle.WaitOne(delay);
            ct.ThrowIfCancellationRequested();
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <inheritdoc cref="Wait"/>
    public async ValueTask WaitAsync(CancellationToken ct)
    {
        while (Obstacle() is var (resumed, delay))
        {
            if (resumed != null) await resumed.WaitAsync(ct).ConfigureAwait(false);
            else await Task.Delay(delay, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
    }

    (Task? Resumed, TimeSpan Delay)? Obstacle()
    {
        lock (gate)
        {
            if (pause != null) return (pause.Task, default);
            Settle();
            if (limit == 0 || debt <= 0) return null;
            var delay = TimeSpan.FromSeconds(debt / limit);
            // Коротше за мілісекунду таймер не вміє: очікування перетворилося б на порожній цикл.
            return (null, delay > Slice ? Slice : delay < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay);
        }
    }

    void Settle()
    {
        long now = Stopwatch.GetTimestamp();
        if (limit > 0) debt = Math.Max(debt - Stopwatch.GetElapsedTime(settledAt, now).TotalSeconds * limit, -0.1 * limit);
        settledAt = now;
    }
}
