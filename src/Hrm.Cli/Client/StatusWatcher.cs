using System.Text.Json;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Client;

public sealed record WatchOptions
{
    /// <summary>Số lần liên tiếp tối đa được kết nối lại mà không nhận thêm sự kiện nào trước khi bỏ cuộc.</summary>
    public int MaxReconnects { get; init; } = 10;

    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary><c>null</c>: dùng SSE. Có giá trị: polling <c>GET {id}</c> theo chu kỳ này (khi proxy chặn SSE).</summary>
    public TimeSpan? PollInterval { get; init; }
}

/// <summary>Kết quả theo dõi: hoặc sự kiện trạng thái cuối, hoặc lỗi khiến phải bỏ cuộc.</summary>
public sealed record WatchOutcome(WorkRequestStatusEvent? Final, ApiError? Error);

/// <summary>
/// Theo dõi trạng thái một WorkRequest đến khi kết thúc. Với SSE, mất kết nối (hoặc server đóng luồng sớm) được xử lý
/// bằng kết nối lại có backoff luỹ thừa; bộ đếm lỗi được đặt lại mỗi khi nhận được sự kiện mới.
/// Lỗi vĩnh viễn (401/403, 404, 400) dừng ngay.
/// </summary>
public sealed class StatusWatcher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AitaskClient _client;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly WatchOptions _options;

    public StatusWatcher(
        AitaskClient client,
        Func<TimeSpan, CancellationToken, Task> delay,
        WatchOptions? options = null
    )
    {
        _client = client;
        _delay = delay;
        _options = options ?? new WatchOptions();
    }

    /// <summary>Gọi mỗi khi trạng thái đổi (và lần đầu tiên nhận được trạng thái). Đối số 2: JSON gốc của sự kiện.</summary>
    public Action<WorkRequestStatusEvent, string>? OnChange { get; init; }

    /// <summary>Thông báo tiến trình cho người dùng, ví dụ đang kết nối lại.</summary>
    public Action<string>? OnNotice { get; init; }

    /// <summary>Trạng thái cuối cùng đã thấy (kể cả khi bỏ cuộc giữa chừng).</summary>
    public WorkRequestState? LastStatus { get; private set; }

    public async Task<WatchOutcome> RunAsync(Guid id, CancellationToken ct)
    {
        WorkRequestStatusEvent? terminal = null;
        var failures = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var gotEvent = false;
            bool OnEvent(WorkRequestStatusEvent ev, string raw)
            {
                gotEvent = true;
                if (LastStatus != ev.Status)
                {
                    LastStatus = ev.Status;
                    OnChange?.Invoke(ev, raw);
                }
                if (!ev.Status.IsTerminal())
                    return true;
                terminal = ev;
                return false;
            }

            var error = _options.PollInterval is { } interval
                ? await PollAsync(id, interval, OnEvent, ct)
                : await _client.StreamStatusAsync(id, OnEvent, ct);

            if (terminal is not null)
                return new WatchOutcome(terminal, null);
            if (error is { IsRetryable: false })
                return new WatchOutcome(null, error);

            failures = gotEvent ? 1 : failures + 1;
            if (failures > _options.MaxReconnects)
            {
                return new WatchOutcome(
                    null,
                    error
                        ?? new ApiError(
                            ApiErrorKind.Network,
                            $"lost the connection to the API {_options.MaxReconnects} times in a row; giving up."
                        )
                );
            }

            var wait = NextDelay(failures, error);
            OnNotice?.Invoke(
                $"connection lost ({error?.Message.TrimEnd('.') ?? "closed by the server"}); "
                    + $"reconnecting in {wait.TotalSeconds:0.#}s ({failures}/{_options.MaxReconnects})"
            );
            await _delay(wait, ct);
        }
    }

    private TimeSpan NextDelay(int failures, ApiError? error)
    {
        var exponent = Math.Min(failures - 1, 16);
        var backoff = TimeSpan.FromTicks(
            Math.Min(_options.MaxBackoff.Ticks, _options.InitialBackoff.Ticks << exponent)
        );
        if (error?.RetryAfter is { } retryAfter && retryAfter > backoff)
            return retryAfter < _options.MaxBackoff * 2 ? retryAfter : _options.MaxBackoff * 2;
        return backoff;
    }

    private async Task<ApiError?> PollAsync(
        Guid id,
        TimeSpan interval,
        Func<WorkRequestStatusEvent, string, bool> onEvent,
        CancellationToken ct
    )
    {
        while (true)
        {
            var result = await _client.GetAsync(id, ct);
            if (result.Error is not null)
                return result.Error;

            var detail = result.Value!;
            var ev = new WorkRequestStatusEvent(
                detail.Id,
                detail.Status,
                detail.Summary,
                DateTime.UtcNow
            );
            if (!onEvent(ev, JsonSerializer.Serialize(ev, JsonOptions)))
                return null;
            await _delay(interval, ct);
        }
    }
}
