using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Indexing;

/// <summary>Cấu hình mục <c>Indexing</c> (plan 010): lập chỉ mục mã nguồn và đưa ngữ cảnh vào prompt.</summary>
public sealed class IndexingOptions
{
    public const string SectionName = "Indexing";

    /// <summary>Công tắc tổng: false = API index từ chối, Worker không nhận job index và run không chèn ngữ cảnh.</summary>
    public bool Enabled { get; set; } = true;

    // ---- Chọn file ----

    /// <summary>
    /// Glob loại trừ bổ sung (cú pháp như <c>files_scope</c>: <c>**</c>, <c>*</c>, <c>?</c>, phân cách <c>/</c>).
    /// CỘNG THÊM vào danh sách có sẵn trong mã (thư mục build, .git, file nhạy cảm): cấu hình không gỡ được các mục có sẵn.
    /// </summary>
    public List<string> Exclude { get; set; } = new();

    /// <summary>Phần mở rộng được lập chỉ mục (có dấu chấm, không phân biệt hoa thường).</summary>
    public List<string> Extensions { get; set; } = new(IndexDefaults.Extensions);

    /// <summary>File lớn hơn giới hạn này chỉ được lập chỉ mục phần đầu (cắt ở ranh giới dòng).</summary>
    public long MaxFileBytes { get; set; } = 256 * 1024;

    /// <summary>File lớn hơn giới hạn này bị bỏ qua hẳn (thường là file sinh tự động/minified).</summary>
    public long SkipFileBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>Số ký tự tối đa của một chunk; vượt thì chia theo cửa sổ dòng.</summary>
    public int MaxChunkChars { get; set; } = 4000;

    /// <summary>Kích thước cửa sổ dòng của chunk theo dòng.</summary>
    public int LineWindow { get; set; } = 60;

    /// <summary>Số dòng chồng lấn giữa hai cửa sổ liên tiếp.</summary>
    public int LineOverlap { get; set; } = 10;

    public int MaxChunksPerFile { get; set; } = 200;

    /// <summary>Trần số file của một job (chặn repo khổng lồ làm cháy chi phí embedding).</summary>
    public int MaxFilesPerJob { get; set; } = 20000;

    // ---- Embedding & ghi Qdrant ----

    public int EmbeddingBatchSize { get; set; } = 16;
    public int UpsertBatchSize { get; set; } = 64;

    // ---- Ngữ cảnh cho prompt ----

    /// <summary>Có chèn ngữ cảnh vào prompt khi request không chỉ định (<c>UseCodeContext</c> null).</summary>
    public bool ContextEnabledByDefault { get; set; } = true;

    public int TopK { get; set; } = 8;

    /// <summary>Điểm tương đồng tối thiểu; kết quả dưới ngưỡng bị bỏ (tránh ngữ cảnh gây nhiễu).</summary>
    public double MinScore { get; set; } = 0.6;

    /// <summary>Ngân sách token ngữ cảnh theo tier model (plan 002). 0 hoặc thiếu = không chèn.</summary>
    public Dictionary<ModelTier, int> ContextBudgetTokens { get; set; } =
        new()
        {
            [ModelTier.T0] = 0,
            [ModelTier.T1] = 1500,
            [ModelTier.T2] = 3000,
            [ModelTier.T3] = 6000,
            [ModelTier.T4] = 10000,
        };

    /// <summary>Trần token của một đoạn: một chunk dài không được nuốt cả ngân sách.</summary>
    public int MaxSnippetTokens { get; set; } = 800;

    /// <summary>Số ký tự tối đa của câu truy vấn gửi đi embedding.</summary>
    public int QueryMaxChars { get; set; } = 4000;

    public int SearchTimeoutSeconds { get; set; } = 15;

    // ---- Làm mới tự động trước run ----

    /// <summary>Trước run, nếu repo đã có chỉ mục nhưng commit cũ hơn HEAD thì làm mới (chỉ phần thay đổi).</summary>
    public bool AutoRefresh { get; set; } = true;

    /// <summary>Số file thay đổi tối đa được làm mới đồng bộ; vượt thì đưa vào job nền và dùng chỉ mục cũ cho run này.</summary>
    public int AutoRefreshMaxFiles { get; set; } = 200;

    public int AutoRefreshTimeoutSeconds { get; set; } = 120;

    // ---- Worker ----

    /// <summary>Queue RabbitMQ nhận job index (tách khỏi queue chạy AI để job dài không chặn hàng đợi việc).</summary>
    public string Queue { get; set; } = "hrm.index";

    public int MaxConcurrentJobs { get; set; } = 1;

    /// <summary>Job ở trạng thái Running quá lâu không cập nhật (Worker chết) được phép nhận lại.</summary>
    public int StaleJobMinutes { get; set; } = 30;

    public int BudgetFor(ModelTier tier) =>
        ContextBudgetTokens.TryGetValue(tier, out var budget) ? Math.Max(0, budget) : 0;
}

/// <summary>Giá trị mặc định cố định trong mã (không cấu hình gỡ được phần nhạy cảm).</summary>
public static class IndexDefaults
{
    public static readonly string[] Extensions =
    {
        ".cs",
        ".csx",
        ".razor",
        ".cshtml",
        ".sql",
        ".json",
        ".yml",
        ".yaml",
        ".xml",
        ".csproj",
        ".props",
        ".targets",
        ".md",
        ".ts",
        ".tsx",
        ".js",
        ".jsx",
        ".mjs",
        ".py",
        ".java",
        ".kt",
        ".go",
        ".rs",
        ".rb",
        ".php",
        ".c",
        ".h",
        ".cpp",
        ".hpp",
        ".sh",
        ".ps1",
        ".psm1",
        ".dockerfile",
        ".toml",
        ".ini",
        ".html",
        ".css",
        ".scss",
        ".vue",
        ".proto",
    };

    /// <summary>Thư mục sinh ra/phụ thuộc: không có giá trị làm ngữ cảnh và thường rất lớn.</summary>
    public static readonly string[] ExcludedPaths =
    {
        "**/.git/**",
        "**/.vs/**",
        "**/.idea/**",
        "**/bin/**",
        "**/obj/**",
        "**/node_modules/**",
        "**/packages/**",
        "**/.ai-run/**",
        "**/dist/**",
        "**/coverage/**",
        "**/TestResults/**",
        "**/*.min.js",
        "**/*.min.css",
        "**/package-lock.json",
        "**/yarn.lock",
        "**/pnpm-lock.yaml",
        "**/packages.lock.json",
        "**/*.designer.cs",
        "**/*.Designer.cs",
        "**/*.g.cs",
        "**/*.g.i.cs",
    };

    /// <summary>
    /// File nhạy cảm theo TÊN: không bao giờ được đọc để embedding, bất kể cấu hình. Mẫu cấu hình mẫu
    /// (<c>.env.example</c>...) được cho phép vì không chứa giá trị thật.
    /// </summary>
    public static readonly string[] SensitivePaths =
    {
        "**/.env",
        "**/.env.*",
        "**/*.env",
        "**/*.pem",
        "**/*.key",
        "**/*.pfx",
        "**/*.p12",
        "**/*.jks",
        "**/*.keystore",
        "**/*.kdbx",
        "**/*.ovpn",
        "**/*.p8",
        "**/*.cer",
        "**/*.crt",
        "**/id_rsa",
        "**/id_rsa.*",
        "**/id_dsa",
        "**/id_ecdsa",
        "**/id_ed25519",
        "**/*.ppk",
        "**/.npmrc",
        "**/.pypirc",
        "**/.netrc",
        "**/.git-credentials",
        "**/.htpasswd",
        "**/credentials",
        "**/credentials.*",
        "**/secrets",
        "**/secrets.*",
        "**/secret",
        "**/secret.*",
        "**/*.secret",
        "**/*.secrets",
        "**/*.secrets.*",
        "**/*secret*.json",
        "**/*secrets*.json",
        "**/service-account*.json",
        "**/*serviceaccount*.json",
        "**/*.tfstate",
        "**/*.tfstate.*",
        "**/*.tfvars",
        "**/kubeconfig",
        "**/.kube/config",
        "**/appsettings.Production.json",
        "**/appsettings.*.local.json",
        "**/*.pubxml.user",
        "**/*.user",
        "**/secrets/**",
        "**/.secrets/**",
        "**/.ssh/**",
        "**/.aws/**",
        "**/.gnupg/**",
        "**/.docker/config.json",
    };

    /// <summary>Ngoại lệ cho <see cref="SensitivePaths"/>: file mẫu không chứa bí mật thật.</summary>
    public static readonly string[] SensitiveExceptions =
    {
        "**/.env.example",
        "**/.env.sample",
        "**/.env.template",
        "**/.env.dist",
    };
}
