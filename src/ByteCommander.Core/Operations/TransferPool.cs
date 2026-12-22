using System.Runtime.ExceptionServices;

namespace ByteCommander.Core.Operations;

/// <summary>
/// Паралельне виконання однієї операції. Дерево обходить один потік (він же питає про конфлікти й створює каталоги),
/// а вміст файлів передають робочі. Кількість потоків береться з <see cref="TransferControl"/> перед кожним файлом,
/// тож її можна змінити на ходу. Перша помилка робочого потоку зупиняє всю операцію.
/// </summary>
public sealed class TransferPool : IDisposable
{
    readonly object gate = new();
    readonly TransferControl control;
    readonly CancellationTokenSource stop;
    /// <summary>Призначення, які зараз пишуться.</summary>
    readonly HashSet<string> busy = new(StringComparer.OrdinalIgnoreCase);
    int active;
    int ceiling = TransferControl.MaxThreads;
    Exception? failure;

    public TransferPool(TransferControl control, CancellationToken ct)
    {
        this.control = control;
        stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Token = stop.Token;
    }

    /// <summary>Скасовується користувачем або помилкою будь-якого потоку.</summary>
    public CancellationToken Token { get; }

    public int Active { get { lock (gate) return active; } }

    /// <summary>Виконує обхід і чекає всіх робочих потоків — також якщо щось не вдалося.</summary>
    public void Run(Action walk)
    {
        try
        {
            walk();
            Drain();
        }
        catch (Exception ex)
        {
            // Скасування через помилку робочого потоку — лише наслідок: назовні йде сама помилка.
            lock (gate) failure ??= ex;
            stop.Cancel();
            lock (gate)
                while (active > 0) Monitor.Wait(gate);
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>
    /// Чекає, поки можна братися за наступний файл. true — у <see cref="Start"/>; false — потік один, усе попереднє
    /// завершено, і файл треба передати просто тут.
    /// </summary>
    public bool WaitSlot()
    {
        control.Wait(Token);
        lock (gate)
        {
            while (true)
            {
                Token.ThrowIfCancellationRequested();
                int max = Math.Min(control.Threads, ceiling);
                if (max <= 1 && active == 0) return false;
                if (max > 1 && active < max) return true;
                // Тайм-аут — щоб помітити збільшену кількість потоків.
                Monitor.Wait(gate, 200);
            }
        }
    }

    /// <summary>Передає файл в окремому потоці.</summary>
    /// <param name="target">Призначення: поки воно пишеться, <see cref="IsBusy"/> повертає true.</param>
    public void Start(string target, Action job)
    {
        lock (gate)
        {
            active++;
            busy.Add(target);
        }
        // Потік блокується на диску й мережі; потоки пулу потрібні самим мережевим бібліотекам.
        _ = Task.Factory.StartNew(() => Execute(target, job), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    void Execute(string target, Action job)
    {
        try
        {
            job();
        }
        catch (Exception ex)
        {
            lock (gate) failure ??= ex;
            stop.Cancel();
        }
        finally
        {
            lock (gate)
            {
                active--;
                busy.Remove(target);
                Monitor.PulseAll(gate);
            }
        }
    }

    public bool IsBusy(string target)
    {
        lock (gate) return busy.Contains(target);
    }

    /// <summary>Чекає завершення всіх розпочатих файлів.</summary>
    public void Drain()
    {
        lock (gate)
            while (active > 0) Monitor.Wait(gate);
        Token.ThrowIfCancellationRequested();
    }

    /// <summary>Більше потоків, ніж <paramref name="threads"/>, не запускати (сервер не приймає стільки з’єднань).</summary>
    public void LimitTo(int threads)
    {
        lock (gate) ceiling = Math.Clamp(threads, 1, ceiling);
    }

    public void Dispose() => stop.Dispose();
}
