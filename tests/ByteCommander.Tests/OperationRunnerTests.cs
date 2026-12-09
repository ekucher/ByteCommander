using ByteCommander.Services;

namespace ByteCommander.Tests;

/// <summary>
/// OperationRunner без WPF: фейковий presenter записує виклики, робота виконується синхронно всередині Task.Run,
/// тож тести не залежать від таймінгів (без sleep).
/// </summary>
public sealed class OperationRunnerTests
{
    sealed class FakePresenter : IOperationPresenter
    {
        readonly List<string> calls = new();
        public ProgressState? State { get; private set; }
        public CancellationTokenSource? Cancel { get; private set; }
        public List<string> Errors { get; } = new();

        public IReadOnlyList<string> Calls { get { lock (calls) return calls.ToList(); } }
        public void Record(string call) { lock (calls) calls.Add(call); }

        public void Begin(string title, ProgressState state, CancellationTokenSource cancel)
        {
            State = state;
            Cancel = cancel;
            Record("Begin:" + title);
        }

        public void Finish() => Record("Finish");

        public void ShowError(string message)
        {
            Errors.Add(message);
            Record("ShowError");
        }
    }

    static ConflictChoice NoConflicts(string src, string dst) => throw new InvalidOperationException("конфліктів не очікується");

    [Fact]
    public async Task Success_BeginWorkFinish_NoError_Completed()
    {
        var p = new FakePresenter();
        bool onPool = false;
        var outcome = await new OperationRunner(p).RunAsync("Копіювання", NoConflicts, (op, ct) =>
        {
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            p.Record("work");
        });

        Assert.Equal(new[] { "Begin:Копіювання", "work", "Finish" }, p.Calls);
        Assert.Empty(p.Errors);
        Assert.True(outcome.Completed);
        Assert.False(outcome.Canceled);
        Assert.Same(p.State, outcome.State);
        Assert.True(onPool, "робота має виконуватись у робочому потоці (Task.Run)");
    }

    [Fact]
    public async Task WorkReceivesTokenOfPresenterCancellationSource()
    {
        var p = new FakePresenter();
        bool same = false;
        // Після RunAsync джерело скасування вже звільнене (using), тому порівнюємо всередині роботи.
        await new OperationRunner(p).RunAsync("X", NoConflicts, (op, ct) => same = ct == p.Cancel!.Token);

        Assert.True(same);
    }

    [Fact]
    public async Task PartialErrors_FinishThenShowError_WithList_NotCompleted()
    {
        var p = new FakePresenter();
        var outcome = await new OperationRunner(p).RunAsync("Копіювання", NoConflicts, (op, ct) =>
        {
            op.Errors.Add("a.txt: помилка 1");
            op.Errors.Add("b.txt: помилка 2");
        });

        Assert.Equal(new[] { "Begin:Копіювання", "Finish", "ShowError" }, p.Calls);
        Assert.Equal("Копіювання: завершено з помилками (2):\n\na.txt: помилка 1\nb.txt: помилка 2", Assert.Single(p.Errors));
        Assert.False(outcome.Completed);
        Assert.False(outcome.Canceled);
    }

    [Fact]
    public async Task ManyErrors_ListTruncatedTo15WithRemainder()
    {
        var p = new FakePresenter();
        await new OperationRunner(p).RunAsync("Видалення", NoConflicts, (op, ct) =>
        {
            for (int i = 1; i <= 17; i++) op.Errors.Add("e" + i);
        });

        var expected = "Видалення: завершено з помилками (17):\n\n" + string.Join("\n", Enumerable.Range(1, 15).Select(i => "e" + i))
            + "\n… і ще 2";
        Assert.Equal(expected, Assert.Single(p.Errors));
    }

    [Fact]
    public async Task FatalError_FinishThenShowErrorWithMessageOnly_NotCompleted_NotCanceled()
    {
        var p = new FakePresenter();
        var outcome = await new OperationRunner(p).RunAsync("Переміщення", NoConflicts, (op, ct) =>
        {
            op.Errors.Add("ігнорується, бо є фатальна помилка");
            throw new IOException("диск недоступний");
        });

        Assert.Equal(new[] { "Begin:Переміщення", "Finish", "ShowError" }, p.Calls);
        Assert.Equal("диск недоступний", Assert.Single(p.Errors));
        Assert.False(outcome.Completed);
        Assert.False(outcome.Canceled);
    }

    [Fact]
    public async Task Cancel_ThrownOperationCanceled_CanceledWithoutErrorDialog()
    {
        var p = new FakePresenter();
        var outcome = await new OperationRunner(p).RunAsync("Копіювання", NoConflicts, (op, ct) =>
        {
            p.Cancel!.Cancel();               // як кнопка «Скасувати» у вікні прогресу
            ct.ThrowIfCancellationRequested();
        });

        Assert.Equal(new[] { "Begin:Копіювання", "Finish" }, p.Calls);
        Assert.Empty(p.Errors);
        Assert.True(outcome.Canceled);
        Assert.False(outcome.Completed);
    }

    [Fact]
    public async Task Cancel_WorkReturnsNormally_StillCanceled_ErrorsStillShown()
    {
        var p = new FakePresenter();
        var outcome = await new OperationRunner(p).RunAsync("Копіювання", NoConflicts, (op, ct) =>
        {
            op.Errors.Add("a.txt: помилка");
            p.Cancel!.Cancel();
        });

        Assert.Equal(new[] { "Begin:Копіювання", "Finish", "ShowError" }, p.Calls);
        Assert.True(outcome.Canceled);
        Assert.False(outcome.Completed);
    }
}
