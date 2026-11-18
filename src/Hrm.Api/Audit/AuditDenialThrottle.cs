namespace Hrm.Api.Audit;

/// <summary>
/// Giới hạn số dòng <c>auth.denied</c> của request KHÔNG xác thực theo nguồn (plan 025, rủi ro "bảng phình nhanh"):
/// kẻ thử khoá bừa không thể biến mỗi request thành một lần ghi DB không giới hạn. Cửa sổ cố định, trong bộ nhớ từng tiến trình.
/// Bearer đã xác thực nhưng 403 cũng dùng throttle này, API key đã xác thực giữ hành vi cũ.
/// </summary>
public sealed class AuditDenialThrottle
{
    public const int DefaultMaxPerWindow = 20;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(1);
    private const int MaxTrackedSources = 10_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, (DateTime Start, int Count)> _windows = new();
    private readonly PriorityQueue<(string Key, DateTime Start), DateTime> _expiry = new();
    private readonly int _maxPerWindow;
    private readonly TimeSpan _window;
    private readonly TimeProvider _time;

    public AuditDenialThrottle(
        int maxPerWindow = DefaultMaxPerWindow,
        TimeSpan? window = null,
        TimeProvider? time = null
    )
    {
        _maxPerWindow = Math.Max(1, maxPerWindow);
        _window = window ?? DefaultWindow;
        if (_window <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>true = được ghi. false = nguồn này đã hết hạn mức trong cửa sổ hiện tại (dòng bị bỏ qua).</summary>
    public bool TryAcquire(string source)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        lock (_gate)
        {
            Prune(now);

            if (_windows.TryGetValue(source, out var state) && now - state.Start < _window)
            {
                if (state.Count >= _maxPerWindow)
                    return false;
                _windows[source] = (state.Start, state.Count + 1);
                return true;
            }

            _windows.Remove(source);
            if (_windows.Count >= MaxTrackedSources)
                return false;
            _windows[source] = (now, 1);
            _expiry.Enqueue((source, now), now + _window);
            return true;
        }
    }

    private void Prune(DateTime now)
    {
        // Mỗi request chỉ pop tối đa 256 expired items, không scan/clear mọi active source khi đầy.
        for (
            var i = 0;
            i < 256 && _expiry.TryPeek(out var item, out var expiry) && expiry <= now;
            i++
        )
        {
            _expiry.Dequeue();
            if (_windows.TryGetValue(item.Key, out var state) && state.Start == item.Start)
                _windows.Remove(item.Key);
        }
    }
}
