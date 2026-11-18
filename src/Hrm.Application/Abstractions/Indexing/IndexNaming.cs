using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Tenancy;

namespace Hrm.Application.Abstractions.Indexing;

/// <summary>Quy ước đặt tên tất định cho chỉ mục: collection theo repo+nhánh, khoá repo, id điểm.</summary>
public static class IndexNaming
{
    /// <summary>
    /// Chuẩn hoá URL repo để cùng một repo luôn ra cùng khoá: bỏ thông tin đăng nhập (không để token lọt vào payload/DB),
    /// hạ chữ thường scheme+host, bỏ <c>.git</c> và <c>/</c> ở cuối. Không phải URL tuyệt đối thì chỉ cắt khoảng trắng.
    /// </summary>
    public static string NormalizeRepoUrl(string repoUrl)
    {
        var trimmed = (repoUrl ?? string.Empty).Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return TrimTail(trimmed);

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var authority = uri.IsDefaultPort || uri.Port < 0 ? uri.Host : $"{uri.Host}:{uri.Port}";
        var scheme = uri.Scheme.ToLowerInvariant();
        return $"{scheme}://{authority.ToLowerInvariant()}{TrimTail(path)}";
    }

    private static string TrimTail(string value)
    {
        value = value.TrimEnd('/');
        if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            value = value[..^4];
        return value.TrimEnd('/');
    }

    /// <summary>16 ký tự hex tất định của URL repo đã chuẩn hoá.</summary>
    public static string RepoKey(string repoUrl) => ShortHash(NormalizeRepoUrl(repoUrl), 16);

    /// <summary>Tên gốc collection cho repo+nhánh (chỉ <c>[a-z0-9_]</c>, khớp regex của API tìm kiếm mã).</summary>
    public static string CollectionBase(string repoUrl, string branch) =>
        $"code_{RepoKey(repoUrl)}_{ShortHash(branch.Trim(), 12)}";

    /// <summary>Collection đầy đủ có namespace tenant+project (project mặc định giữ tên gốc, như các collection cũ).</summary>
    public static string Collection(string repoUrl, string branch, Guid tenantId, Guid projectId) =>
        TenantNamespaces.Collection(CollectionBase(repoUrl, branch), tenantId, projectId);

    /// <summary>
    /// Id điểm Qdrant (UUID) tất định theo (repo, nhánh, file, contentHash, lần xuất hiện): chunk không đổi nội dung giữ nguyên id
    /// dù dịch dòng, nên chạy lại không phải embedding/ghi lại.
    /// </summary>
    public static string PointId(
        string repoId,
        string branch,
        string path,
        string contentHash,
        int occurrence
    )
    {
        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes($"{repoId}|{branch}|{path}|{contentHash}|{occurrence}")
        );
        var bytes = new byte[16];
        Array.Copy(hash, bytes, 16);
        return new Guid(bytes).ToString("D");
    }

    public static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string ShortHash(string text, int length) => Sha256Hex(text)[..length];
}

/// <summary>Ước lượng token xấp xỉ theo ký tự (đủ để cắt theo ngân sách; không thay cho tokenizer của model).</summary>
public static class TokenEstimator
{
    private const double CharsPerToken = 3.5;

    public static int Estimate(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : (int)Math.Ceiling(text.Length / CharsPerToken);

    /// <summary>Số ký tự tương ứng với <paramref name="tokens"/> token.</summary>
    public static int CharsFor(int tokens) => (int)Math.Floor(Math.Max(0, tokens) * CharsPerToken);
}
