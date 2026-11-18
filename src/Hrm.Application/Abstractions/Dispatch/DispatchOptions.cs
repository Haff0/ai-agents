namespace Hrm.Application.Abstractions.Dispatch;

/// <summary>Cấu hình mục <c>Dispatch</c> (plan 003): điều phối nhiều AI CLI chạy song song theo work package.</summary>
public sealed class DispatchOptions
{
    public const string SectionName = "Dispatch";

    /// <summary>Số package chạy đồng thời tối đa (<c>max_parallel</c>, mặc định 3 theo director/model-registry.md).</summary>
    public int MaxParallel { get; set; } = 3;

    /// <summary>Tổng lượt chạy implementer tối đa cho một package (kể cả vòng sửa và leo tier). Mặc định 3.</summary>
    public int MaxRunsPerPackage { get; set; } = 3;

    /// <summary>Số lần reviewer được từ chối ở CÙNG một tier trước khi leo tier (lần từ chối thứ N kích hoạt leo thang). Mặc định 2.</summary>
    public int MaxRejectionsPerTier { get; set; } = 2;

    /// <summary>Số lần leo tier tối đa cho một package. Mặc định 1 (director/model-registry.md).</summary>
    public int MaxEscalations { get; set; } = 1;

    /// <summary>Ngân sách tổng lượt chạy CLI (implementer + reviewer) của một plan (<c>max_runs</c>). 0 = không giới hạn.</summary>
    public int MaxRuns { get; set; }

    /// <summary>Gặp package không đạt thì huỷ mọi package còn lại (tiết kiệm chi phí). Mặc định false: nhánh độc lập vẫn chạy.</summary>
    public bool FailFast { get; set; }

    /// <summary>Reviewer chạy ở tier = tier package + bấy nhiêu (0 hoặc 1).</summary>
    public int ReviewerTierBump { get; set; }

    /// <summary>Số lần gọi reviewer khi nó không trả quyết định hợp lệ, trước khi coi package là Blocked.</summary>
    public int ReviewerAttempts { get; set; } = 2;

    /// <summary>Xung đột merge ⇒ giao một lượt role <c>integrator</c> (T3) giải quyết trước khi đánh dấu Blocked.</summary>
    public bool AutoIntegrator { get; set; } = true;

    /// <summary>Thư mục (tương đối gốc repo) chứa <c>&lt;plan&gt;/*.md</c>.</summary>
    public string PackagesRoot { get; set; } = "director/work-packages";

    /// <summary>Thư mục ghi báo cáo tổng hợp <c>&lt;plan&gt;.md</c> (tương đối thư mục làm việc của tiến trình).</summary>
    public string ReportDir { get; set; } = "director/reports";

    /// <summary>
    /// Lệnh kiểm chứng chạy trên nhánh tích hợp (mỗi phần tử một dòng lệnh, không qua shell). Để trống ⇒
    /// <see cref="DefaultVerifyCommands"/> (config binder nối thêm vào danh sách có sẵn nên không đặt mặc định trong list).
    /// </summary>
    public List<string> VerifyCommands { get; set; } = new();

    public static readonly IReadOnlyList<string> DefaultVerifyCommands = new[]
    {
        "dotnet build",
        "dotnet test --filter Category!=Integration",
    };

    public IReadOnlyList<string> EffectiveVerifyCommands =>
        VerifyCommands.Count > 0 ? VerifyCommands : DefaultVerifyCommands;

    public int VerifyTimeoutMinutes { get; set; } = 30;

    /// <summary>Domain mạng cho bước kiểm chứng (khôi phục gói NuGet...). Để trống ⇒ <c>api.nuget.org</c>.</summary>
    public List<string> VerifyNetworkDomains { get; set; } = new();

    public IReadOnlyList<string> EffectiveVerifyNetworkDomains =>
        VerifyNetworkDomains.Count > 0 ? VerifyNetworkDomains : new[] { "api.nuget.org" };

    public string GitUserName { get; set; } = "HRM Director";

    public string GitUserEmail { get; set; } = "director@hrm.invalid";

    public int EffectiveMaxParallel => Math.Clamp(MaxParallel, 1, 16);

    public int EffectiveMaxRunsPerPackage => Math.Clamp(MaxRunsPerPackage, 1, 10);

    public int EffectiveMaxRejectionsPerTier => Math.Clamp(MaxRejectionsPerTier, 1, 5);

    public int EffectiveMaxEscalations => Math.Clamp(MaxEscalations, 0, 4);

    public int EffectiveReviewerAttempts => Math.Clamp(ReviewerAttempts, 1, 3);
}
