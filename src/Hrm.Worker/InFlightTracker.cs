namespace Hrm.Worker;

/// <summary>Đếm số message đang xử lý để tắt êm biết lúc nào đã "cạn".</summary>
public sealed class InFlightTracker
{
    private readonly object _gate = new();
    private int _count;
    private TaskCompletionSource _idle = CompletedSource();

    public int Count
    {
        get
        {
            lock (_gate)
                return _count;
        }
    }

    public IDisposable Enter()
    {
        lock (_gate)
        {
            if (_count++ == 0)
                _idle = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
        }
        return new Releaser(this);
    }

    /// <returns>true nếu không còn message đang xử lý trước khi hết <paramref name="timeout"/>.</returns>
    public async Task<bool> WaitForDrainAsync(TimeSpan timeout)
    {
        Task idle;
        lock (_gate)
            idle = _idle.Task;
        if (idle.IsCompleted)
            return true;
        return await Task.WhenAny(idle, Task.Delay(timeout)) == idle;
    }

    private void Exit()
    {
        lock (_gate)
        {
            if (--_count == 0)
                _idle.TrySetResult();
        }
    }

    private static TaskCompletionSource CompletedSource()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }

    private sealed class Releaser : IDisposable
    {
        private InFlightTracker? _owner;

        public Releaser(InFlightTracker owner) => _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Exit();
    }
}
