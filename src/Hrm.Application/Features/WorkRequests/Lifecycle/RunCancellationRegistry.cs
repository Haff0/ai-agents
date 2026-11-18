using System.Collections.Concurrent;

namespace Hrm.Application.Features.WorkRequests.Lifecycle;

/// <summary>Giữ CancellationTokenSource theo WorkRequestId để Worker huỷ run đang chạy khi nhận sự kiện huỷ.</summary>
public sealed class RunCancellationRegistry
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();

    /// <summary>Đăng ký run; dispose handle để gỡ khỏi registry.</summary>
    public Registration Register(Guid workRequestId, CancellationToken stoppingToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _running[workRequestId] = cts;
        return new Registration(this, workRequestId, cts);
    }

    /// <summary>Trả true nếu có run đang chạy và đã được yêu cầu huỷ.</summary>
    public bool Cancel(Guid workRequestId)
    {
        if (!_running.TryGetValue(workRequestId, out var cts))
            return false;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        return true;
    }

    public bool IsRunning(Guid workRequestId) => _running.ContainsKey(workRequestId);

    public sealed class Registration : IDisposable
    {
        private readonly RunCancellationRegistry _owner;
        private readonly Guid _id;
        private readonly CancellationTokenSource _cts;

        internal Registration(RunCancellationRegistry owner, Guid id, CancellationTokenSource cts)
        {
            _owner = owner;
            _id = id;
            _cts = cts;
        }

        public CancellationToken Token => _cts.Token;

        public void Dispose()
        {
            _owner._running.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(_id, _cts));
            _cts.Dispose();
        }
    }
}
