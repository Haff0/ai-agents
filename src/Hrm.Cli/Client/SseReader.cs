using System.Runtime.CompilerServices;
using System.Text;

namespace Hrm.Cli.Client;

/// <summary>Một sự kiện Server-Sent Events đã gom đủ.</summary>
public readonly record struct SseMessage(string Event, string Data);

/// <summary>
/// Bộ đọc SSE tối giản theo spec WHATWG: bỏ dòng chú thích (heartbeat), gom các dòng <c>data:</c>,
/// chốt sự kiện ở dòng trống. Ném <see cref="TimeoutException"/> nếu quá <c>idleTimeout</c> không nhận được dòng nào
/// (kết nối treo mà không đứt).
/// </summary>
public static class SseReader
{
    /// <summary>Đọc một dòng; quá <paramref name="idleTimeout"/> không có dữ liệu thì ném <see cref="TimeoutException"/> (trừ khi đã bị huỷ).</summary>
    private static async Task<string?> ReadLineAsync(
        TextReader reader,
        TimeSpan idleTimeout,
        CancellationToken ct
    )
    {
        var readTask = reader.ReadLineAsync(ct).AsTask();
        var timeoutTask = Task.Delay(idleTimeout, ct);
        var completed = await Task.WhenAny(readTask, timeoutTask).ConfigureAwait(false);
        if (completed == timeoutTask)
        {
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException(
                $"no data from the server for {idleTimeout.TotalSeconds:0.#}s."
            );
        }
        return await readTask.ConfigureAwait(false);
    }

    /// <summary>Tách <c>field: value</c>; chỉ bỏ MỘT khoảng trắng đầu của value theo spec.</summary>
    private static (string Field, string Value) SplitField(string line)
    {
        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? string.Empty : line[(colon + 1)..];
        return (field, value.StartsWith(' ') ? value[1..] : value);
    }

    public static async IAsyncEnumerable<SseMessage> ReadAsync(
        TextReader reader,
        TimeSpan idleTimeout,
        [EnumeratorCancellation] CancellationToken ct = default
    )
    {
        var eventName = "message";
        var data = new StringBuilder();
        var hasData = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var line = await ReadLineAsync(reader, idleTimeout, ct).ConfigureAwait(false);
            if (line is null)
                yield break; // hết luồng; sự kiện dở dang bị bỏ theo spec

            if (line.Length == 0)
            {
                if (hasData)
                    yield return new SseMessage(eventName, data.ToString());
                eventName = "message";
                data.Clear();
                hasData = false;
                continue;
            }

            if (line[0] == ':')
                continue; // chú thích / heartbeat

            var (field, value) = SplitField(line);
            switch (field)
            {
                case "event":
                    eventName = value;
                    break;
                case "data":
                    if (hasData)
                        data.Append('\n');
                    data.Append(value);
                    hasData = true;
                    break;
                default:
                    // "id" và "retry" không dùng: server hiện không phát Last-Event-ID.
                    break;
            }
        }
    }
}
