namespace Hrm.Worker.Dispatch;

/// <summary>Tham số của <c>hrm-worker dispatch</c> (plan 003).</summary>
public sealed record DispatchArguments(
    string PlanId,
    string? RepoUrl,
    string BaseBranch,
    string? PackagesDirectory,
    bool Approve,
    string? ReportDirectory,
    int? MaxParallel,
    int? MaxRuns,
    bool Publish = false,
    Guid? WorkRequestId = null,
    bool DryRun = false
)
{
    public const string Usage = """
        Cách dùng: hrm-worker dispatch --plan <id> [--repo <url>] [--base <nhánh>] [--packages <thư mục>]
                                       [--approve] [--publish] [--dry-run] [--max-parallel N] [--max-runs N]
                                       [--report-dir <thư mục>] [--work-request-id <guid>]

          --plan             Mã plan (khớp thư mục director/work-packages/<plan>).
          --repo             URL repo (https/ssh). Bắt buộc khi --approve hoặc khi không có --packages.
          --base             Nhánh gốc (mặc định main). Nhánh tích hợp là integration/<plan>; không bao giờ ghi vào nhánh gốc.
          --packages         Đọc package từ thư mục cục bộ thay vì từ repo.
          --dry-run          Xem DAG/routing/ước tính từ --packages; không workspace, CLI hay publish.
          --approve          Người đã duyệt DAG: bắt đầu chạy AI. Không có cờ này lệnh chỉ kiểm tra và in DAG.
          --publish          Sau khi tất cả Accepted và build/test xanh: đẩy nhánh tích hợp và tạo/cập nhật draft PR.
          --max-parallel     Số package chạy song song tối đa (mặc định Dispatch:MaxParallel = 3).
          --max-runs         Ngân sách tổng lượt chạy CLI của plan (0 = không giới hạn).
          --report-dir       Thư mục ghi báo cáo <plan>.md/.json (mặc định Dispatch:ReportDir = director/reports).
          --work-request-id  Tùy chọn: cập nhật WorkRequest được chỉ định với URL/số/trạng thái PR sau khi publish thành công.

        Mã thoát: 0 xanh; 1 chưa đạt (package không Accepted hoặc build/test lỗi); 2 plan/tham số sai;
                  3 chờ duyệt DAG; 4 môi trường chưa sẵn sàng (CLI/sandbox/workspace); 130 bị huỷ.
        """;

    /// <summary>Giá trị đang gom trong lúc đọc dòng lệnh, trước khi kiểm tra tổ hợp và dựng <see cref="DispatchArguments"/>.</summary>
    private sealed class Draft
    {
        public string? Plan { get; set; }
        public string? Repo { get; set; }
        public string? Packages { get; set; }
        public string? Report { get; set; }
        public string? WorkRequestId { get; set; }
        public string BaseBranch { get; set; } = "main";
        public bool Approve { get; set; }
        public bool Publish { get; set; }
        public bool DryRun { get; set; }
        public int? MaxParallel { get; set; }
        public int? MaxRuns { get; set; }
    }

    /// <param name="args">Các tham số SAU từ khoá <c>dispatch</c>.</param>
    public static (DispatchArguments? Value, string? Error) Parse(IReadOnlyList<string> args)
    {
        var draft = new Draft();
        for (var i = 0; i < args.Count; i++)
        {
            string? Value()
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return null;
                return args[++i];
            }

            if (Apply(draft, args[i], Value) is { } error)
                return (null, error);
        }

        return Validate(draft) is { } invalid ? (null, invalid) : (Build(draft), null);
    }

    /// <summary>Áp một tham số vào bản nháp; trả thông báo lỗi nếu thiếu/sai giá trị.</summary>
    private static string? Apply(Draft d, string arg, Func<string?> value)
    {
        switch (arg)
        {
            case "--dry-run":
                d.DryRun = true;
                return null;
            case "--plan" or "-p":
                return Take(value, "--plan cần một giá trị.", v => d.Plan = v);
            case "--repo":
                return Take(value, "--repo cần một giá trị.", v => d.Repo = v);
            case "--base":
                d.BaseBranch = value() ?? string.Empty;
                return d.BaseBranch.Length == 0 ? "--base cần một giá trị." : null;
            case "--packages":
                return Take(value, "--packages cần một giá trị.", v => d.Packages = v);
            case "--report-dir":
                return Take(value, "--report-dir cần một giá trị.", v => d.Report = v);
            case "--work-request-id":
                d.WorkRequestId = value();
                if (d.WorkRequestId is null)
                    return "--work-request-id cần một giá trị GUID.";
                return !Guid.TryParse(d.WorkRequestId, out var id) || id == Guid.Empty
                    ? "--work-request-id phải là GUID hợp lệ."
                    : null;
            case "--approve":
                d.Approve = true;
                return null;
            case "--publish":
                d.Publish = true;
                return null;
            case "--max-parallel":
                if (!int.TryParse(value(), out var parallel) || parallel < 1)
                    return "--max-parallel phải là số nguyên >= 1.";
                d.MaxParallel = parallel;
                return null;
            case "--max-runs":
                if (!int.TryParse(value(), out var runs) || runs < 0)
                    return "--max-runs phải là số nguyên >= 0.";
                d.MaxRuns = runs;
                return null;
            default:
                return $"Tham số không nhận ra: '{arg}'.";
        }
    }

    private static string? Take(Func<string?> value, string missing, Action<string> set)
    {
        var v = value();
        if (v is null)
            return missing;
        set(v);
        return null;
    }

    /// <summary>Các ràng buộc giữa nhiều tham số; thứ tự kiểm tra quyết định thông báo lỗi nào hiện ra.</summary>
    private static string? Validate(Draft d)
    {
        if (d.DryRun && (d.Approve || d.Publish || string.IsNullOrWhiteSpace(d.Packages)))
            return "--dry-run requires --packages and cannot combine --approve/--publish.";
        if (d.Publish && !d.Approve)
            return "--publish yêu cầu --approve trước đó.";
        if (string.IsNullOrWhiteSpace(d.Plan))
            return "Thiếu --plan.";
        if (
            string.IsNullOrWhiteSpace(d.Repo)
            && (d.Approve || string.IsNullOrWhiteSpace(d.Packages))
        )
            return "Thiếu --repo (bắt buộc khi --approve hoặc khi không dùng --packages).";
        return null;
    }

    private static DispatchArguments Build(Draft d)
    {
        Guid? requestId =
            string.IsNullOrWhiteSpace(d.WorkRequestId) ? null
            : Guid.TryParse(d.WorkRequestId, out var id) && id != Guid.Empty ? id
            : null;
        return new DispatchArguments(
            d.Plan!,
            d.Repo,
            d.BaseBranch,
            d.Packages,
            d.Approve,
            d.Report,
            d.MaxParallel,
            d.MaxRuns,
            d.Publish,
            requestId,
            d.DryRun
        );
    }
}
