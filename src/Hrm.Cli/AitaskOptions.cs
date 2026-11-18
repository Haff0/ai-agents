using Hrm.Cli.Client;

namespace Hrm.Cli;

/// <summary>Các điểm tuỳ biến của <see cref="AitaskApp"/>; mặc định là hành vi thật, test thay thế để chạy nhanh và cô lập.</summary>
public sealed record AitaskOptions
{
    /// <summary>File cấu hình người dùng (<c>~/.aitask/config.json</c>). <c>null</c>: không đọc/ghi file.</summary>
    public string? ConfigPath { get; init; }

    /// <summary>Đọc bí mật (API key) cho <c>aitask login</c>; đối số là lời nhắc. <c>null</c>: đọc một dòng từ stdin.</summary>
    public Func<string, string?>? ReadSecret { get; init; }

    /// <summary>Chờ giữa các lần kết nối lại/polling. <c>null</c>: <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }

    /// <summary>Chính sách kết nối lại khi theo dõi (watch/--wait).</summary>
    public WatchOptions Watch { get; init; } = new();

    /// <summary>Quá thời gian này không có byte nào từ luồng SSE thì coi là đứt.</summary>
    public TimeSpan SseIdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
}
