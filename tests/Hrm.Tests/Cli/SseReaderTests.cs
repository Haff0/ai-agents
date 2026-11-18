using Hrm.Cli.Client;

namespace Hrm.Tests.Cli;

public class SseReaderTests
{
    private static async Task<List<SseMessage>> ReadAll(string text, TimeSpan? idle = null)
    {
        var list = new List<SseMessage>();
        await foreach (
            var m in SseReader.ReadAsync(new StringReader(text), idle ?? TimeSpan.FromSeconds(5))
        )
            list.Add(m);
        return list;
    }

    [Fact]
    public async Task ParsesEventsAndIgnoresHeartbeatComments()
    {
        var messages = await ReadAll(
            ": heartbeat\n\nevent: status\ndata: {\"a\":1}\n\n: heartbeat\n\nevent: status\ndata: {\"a\":2}\n\n"
        );

        Assert.Equal(2, messages.Count);
        Assert.All(messages, m => Assert.Equal("status", m.Event));
        Assert.Equal("{\"a\":1}", messages[0].Data);
        Assert.Equal("{\"a\":2}", messages[1].Data);
    }

    [Fact]
    public async Task JoinsMultipleDataLines_AndDefaultsEventNameToMessage()
    {
        var messages = await ReadAll("data: line1\ndata: line2\n\n");

        var m = Assert.Single(messages);
        Assert.Equal("message", m.Event);
        Assert.Equal("line1\nline2", m.Data);
    }

    [Fact]
    public async Task HandlesCrLfAndOptionalSpaceAfterColon()
    {
        var messages = await ReadAll("event:status\r\ndata:no-space\r\n\r\n");

        var m = Assert.Single(messages);
        Assert.Equal("status", m.Event);
        Assert.Equal("no-space", m.Data);
    }

    [Fact]
    public async Task DropsIncompleteEventAtEndOfStream()
    {
        var messages = await ReadAll(
            "event: status\ndata: {\"a\":1}\n\nevent: status\ndata: {\"a\":2}"
        );

        Assert.Single(messages); // sự kiện thứ hai chưa có dòng trống kết thúc → bỏ theo spec
    }

    [Fact]
    public async Task IgnoresIdAndRetryFields()
    {
        var messages = await ReadAll("id: 5\nretry: 1000\ndata: x\n\n");

        Assert.Equal("x", Assert.Single(messages).Data);
    }

    [Fact]
    public async Task ThrowsTimeout_WhenNoDataArrivesWithinIdleWindow()
    {
        var reader = new HangingReader();

        await Assert.ThrowsAsync<TimeoutException>(async () =>
        {
            await foreach (var _ in SseReader.ReadAsync(reader, TimeSpan.FromMilliseconds(100))) { }
        });
    }

    [Fact]
    public async Task CallerCancellation_IsNotReportedAsTimeout()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (
                var _ in SseReader.ReadAsync(
                    new HangingReader(),
                    TimeSpan.FromSeconds(30),
                    cts.Token
                )
            ) { }
        });
    }

    /// <summary>Đọc treo mãi cho tới khi bị huỷ — mô phỏng kết nối TCP còn sống nhưng im lặng.</summary>
    private sealed class HangingReader : TextReader
    {
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }
}
