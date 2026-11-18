using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Plans;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Plans;

/// <summary>
/// Đọc một tệp plan tại commit cố định: clone không checkout, không blob (<c>--filter=blob:none</c>), rồi <c>git show</c>.
/// Thư mục tạm bị xoá sau mỗi lần đọc; không chạy hook, không tải toàn bộ nội dung repo.
/// </summary>
public sealed class GitPlanFileReader(IOptions<WorkspaceOptions> options) : IPlanFileReader
{
    private static readonly Regex RefRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._/-]{0,199}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    public async Task<(string Content, string Commit)> ReadAsync(
        string repoUrl,
        string gitRef,
        string relativePath,
        CancellationToken ct
    )
    {
        // Ref bắt đầu bằng '-' sẽ bị git hiểu là tuỳ chọn.
        if (!RefRegex.IsMatch(gitRef) || gitRef.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid git ref.");
        if (repoUrl.StartsWith('-'))
            throw new InvalidOperationException("Invalid repository URL.");

        var git = options.Value.GitExecutable;
        var timeout = options.Value.GitTimeoutSeconds;
        var temp = Path.Combine(Path.GetTempPath(), "hrm-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var clone = await GitRunner
                .RunAsync(
                    git,
                    temp,
                    [
                        "clone",
                        "--no-checkout",
                        "--filter=blob:none",
                        "--quiet",
                        "--",
                        repoUrl,
                        "repo",
                    ],
                    ct,
                    timeout
                )
                .ConfigureAwait(false);
            if (!clone.Ok)
                throw new InvalidOperationException($"git clone failed (exit {clone.ExitCode}).");

            var repo = Path.Combine(temp, "repo");
            var rev = await GitRunner
                .RunAsync(
                    git,
                    repo,
                    ["rev-parse", "--verify", "--end-of-options", gitRef + "^{commit}"],
                    ct,
                    timeout
                )
                .ConfigureAwait(false);
            if (!rev.Ok)
            {
                // Nhánh từ xa chỉ tồn tại dưới dạng origin/<ref> trong clone mới.
                rev = await GitRunner
                    .RunAsync(
                        git,
                        repo,
                        [
                            "rev-parse",
                            "--verify",
                            "--end-of-options",
                            "origin/" + gitRef + "^{commit}",
                        ],
                        ct,
                        timeout
                    )
                    .ConfigureAwait(false);
            }
            if (!rev.Ok)
                throw new InvalidOperationException("The ref was not found in the repository.");
            var commit = rev.StdOut.Trim();

            var show = await GitRunner
                .RunAsync(git, repo, ["show", $"{commit}:{relativePath}"], ct, timeout)
                .ConfigureAwait(false);
            if (!show.Ok)
                throw new InvalidOperationException("The plan file does not exist at that commit.");
            return (show.StdOut, commit);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
