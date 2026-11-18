namespace Hrm.Application.Abstractions.Plans;

/// <summary>Bước tinh chỉnh bằng LLM text-only (plan 055 phase 5). Tắt mặc định.</summary>
public sealed class DagRefineOptions
{
    public const string SectionName = "PlanRuns:Refine";

    public bool Enabled { get; set; }

    /// <summary>Tên kết nối HTTP trong <c>AiConnections</c>; bắt buộc khi bật. Không có nhà cung cấp mặc định.</summary>
    public string? Connection { get; set; }

    public int MaxRounds { get; set; } = 2;
    public decimal MaxCostUsd { get; set; } = 0.05m;
    public int MaxInputChars { get; set; } = 24_000;
    public int MaxOutputTokens { get; set; } = 4096;
    public int TimeoutSeconds { get; set; } = 60;
}

public sealed record DagRefineReply(string Text, decimal? CostUsd);

/// <summary>Cổng gọi mô hình: chỉ văn bản vào, văn bản ra; không công cụ, không repo.</summary>
public interface IDagRefinerModel
{
    Task<DagRefineReply> CompleteAsync(string prompt, CancellationToken ct);
}
