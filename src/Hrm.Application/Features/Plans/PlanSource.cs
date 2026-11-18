using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Plans;

namespace Hrm.Application.Features.Plans;

/// <summary>
/// Nạp plan (plan 055 phase 2). Nội dung plan là dữ liệu không tin cậy: giới hạn kích thước, che secret, chỉ nhận đường dẫn
/// <c>documentation/plans/[nhóm-trạng-thái/]&lt;id&gt;/&lt;id&gt;.md</c> (hoặc dạng phẳng cũ <c>documentation/plans/&lt;id&gt;.md</c>) và chỉ nhận plan đã <c>approved</c>/<c>in-progress</c> trừ khi có cờ rõ ràng.
/// </summary>
public sealed class PlanSource(IPlanFileReader reader) : IPlanSource
{
    public const int MaxBytes = 512 * 1024;
    public const string PlansDirectory = "documentation/plans/";

    private static readonly Regex IdRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex PathRegex = new(
        @"^documentation/plans/(?:(?:done-verified|done-unverified|not-done)/)?(?:(?<id>[A-Za-z0-9][A-Za-z0-9._-]{0,62})/\k<id>|[A-Za-z0-9][A-Za-z0-9._-]{0,62})\.md$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex StatusRegex = new(
        @"^\s*-\s*\*\*Tr[ạa]ng th[áa]i:?\*\*:?\s*([A-Za-z-]+)",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant
    );
    private static readonly Regex TitleRegex = new(
        @"^#\s+(.+)$",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant
    );
    private static readonly string[] Accepted = ["approved", "in-progress"];
    private static readonly string[] AcceptedWithFlag = ["draft", "done"];

    public async Task<PlanDocument> LoadAsync(PlanSourceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string planId;
        string raw;
        string? commit = null;
        switch (request.Kind)
        {
            case PlanSourceKind.Repo:
                if (string.IsNullOrWhiteSpace(request.RepoUrl))
                    throw new PlanSourceException(
                        PlanSourceCodes.InvalidRequest,
                        "Repo URL is required."
                    );
                var path = NormalizePath(request.PlanPath);
                planId = Path.GetFileNameWithoutExtension(path);
                try
                {
                    (raw, commit) = await reader
                        .ReadAsync(
                            request.RepoUrl,
                            string.IsNullOrWhiteSpace(request.Ref) ? "HEAD" : request.Ref,
                            path,
                            ct
                        )
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    throw new PlanSourceException(
                        PlanSourceCodes.Unreadable,
                        SecretRedactor.Redact($"Cannot read the plan: {ex.Message}")
                    );
                }
                break;
            case PlanSourceKind.Content:
                if (request.PlanId is null || !IdRegex.IsMatch(request.PlanId))
                    throw new PlanSourceException(PlanSourceCodes.InvalidId, "Invalid plan id.");
                planId = request.PlanId;
                raw = request.Content ?? "";
                break;
            default:
                throw new PlanSourceException(
                    PlanSourceCodes.InvalidRequest,
                    "Unknown source kind."
                );
        }

        if (!IdRegex.IsMatch(planId))
            throw new PlanSourceException(PlanSourceCodes.InvalidId, "Invalid plan id.");
        if (Encoding.UTF8.GetByteCount(raw) > MaxBytes)
            throw new PlanSourceException(
                PlanSourceCodes.TooLarge,
                $"The plan exceeds {MaxBytes / 1024} KiB."
            );
        if (string.IsNullOrWhiteSpace(raw))
            throw new PlanSourceException(PlanSourceCodes.Empty, "The plan is empty.");

        var content = Normalize(SecretRedactor.Redact(raw));
        var status = StatusRegex.Match(content) is { Success: true } m
            ? m.Groups[1].Value.ToLowerInvariant()
            : "unknown";
        var allowed =
            Accepted.Contains(status)
            || (request.AllowUnapproved && AcceptedWithFlag.Contains(status));
        if (!allowed)
            throw new PlanSourceException(
                PlanSourceCodes.NotApproved,
                $"Plan status '{status}' is not accepted for a plan run."
            );
        var title = TitleRegex.Match(content) is { Success: true } t
            ? t.Groups[1].Value.Trim()
            : planId;
        return new PlanDocument(
            planId,
            title,
            status,
            content,
            Hash(content),
            request.Kind,
            commit
        );
    }

    internal static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new PlanSourceException(PlanSourceCodes.InvalidPath, "Plan path is required.");
        var p = path.Trim();
        if (
            p.Contains('\\')
            || p.Contains("..", StringComparison.Ordinal)
            || p.StartsWith('/')
            || p.Contains(':')
            || p.Contains('\0')
            || !PathRegex.IsMatch(p)
        )
            throw new PlanSourceException(
                PlanSourceCodes.InvalidPath,
                "The plan path must be documentation/plans/<id>/<id>.md (optionally under a status group: done-verified, done-unverified or not-done; the flat documentation/plans/<id>.md is also accepted)."
            );
        return p;
    }

    private static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return string.Join('\n', lines.Select(l => l.TrimEnd())).TrimEnd('\n') + "\n";
    }

    private static string Hash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
}
