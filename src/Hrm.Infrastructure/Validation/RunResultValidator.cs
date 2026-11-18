using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Validation;

/// <summary>
/// Validates the artifacts an AI CLI run left in .ai-run/ against director/output-contract.md.
/// Independent re-run of build/test is intentionally not done here.
/// </summary>
public sealed class RunResultValidator : IRunResultValidator
{
    private const string ArtifactDir = ".ai-run";

    private static readonly Regex PackageIdRegex = new("^[A-Za-z0-9._-]+$", RegexOptions.Compiled);
    private static readonly Regex CommitRegex = new("^[0-9a-fA-F]{7,64}$", RegexOptions.Compiled);
    private static readonly string[] Statuses = { "completed", "blocked", "failed" };
    private static readonly string[] Changes = { "added", "modified", "deleted" };
    private static readonly string[] Tiers = { "T0", "T1", "T2", "T3", "T4" };
    private static readonly string[] ForbiddenPatterns =
    {
        "**/*.user",
        "**/.env",
        "**/.env.*",
        "**/*.pem",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false,
    };

    private readonly WorkspaceOptions _options;

    public RunResultValidator(IOptions<WorkspaceOptions> options)
    {
        _options = options.Value;
    }

    /// <summary>Đầu vào kiểm tra cùng thư mục artifact và danh sách lỗi đang gom.</summary>
    private sealed record Check(
        RunValidationInput Input,
        string Workspace,
        string Dir,
        List<ValidationFailure> Failures
    )
    {
        public void Fail(string code, string message) => Failures.Add(new(code, message));
    }

    public async Task<ValidationReport> ValidateAsync(
        RunValidationInput input,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        var ws = Path.GetFullPath(input.WorkspacePath);
        var check = new Check(input, ws, Path.Combine(ws, ArtifactDir), []);

        var result = await ReadResultAsync(check, cancellationToken);
        CheckArtifacts(check);

        // 3 + 5. scope and forbidden files
        List<(string Status, string Path)>? changed = null;
        if (!CommitRegex.IsMatch(input.BaseCommit ?? string.Empty))
            check.Fail(ValidationCodes.GitError, "BaseCommit is not a valid commit id.");
        else
        {
            changed = await GetChangedFilesAsync(
                ws,
                input.BaseCommit!,
                check.Failures,
                cancellationToken
            );
        }

        CheckScope(check, changed, result);
        await CheckPatchFileAsync(check, changed, cancellationToken);
        return new ValidationReport(check.Failures.Count == 0, check.Failures, result);
    }

    /// <summary>Bước 1: đọc và kiểm tra schema result.json; trả kết quả đã giải mã khi hợp lệ.</summary>
    private static async Task<RunResult?> ReadResultAsync(Check check, CancellationToken ct)
    {
        var resultPath = Path.Combine(check.Dir, "result.json");
        if (!File.Exists(resultPath))
        {
            check.Fail(ValidationCodes.MissingArtifact, "Missing .ai-run/result.json");
            return null;
        }
        try
        {
            var text = await File.ReadAllTextAsync(resultPath, ct);
            using var doc = JsonDocument.Parse(text);
            var errors = ValidateSchema(doc.RootElement, check.Input.ExpectedPackageId);
            var result =
                errors.Count == 0
                    ? JsonSerializer.Deserialize<RunResult>(
                        doc.RootElement.GetRawText(),
                        JsonOptions
                    )
                    : null;
            foreach (var e in errors)
                check.Fail(ValidationCodes.Schema, e);
            return result;
        }
        catch (JsonException ex)
        {
            check.Fail(ValidationCodes.Schema, $"result.json is not valid JSON: {ex.Message}");
            return null;
        }
    }

    /// <summary>Bước 2: các artifact bắt buộc phải có trong <c>.ai-run/</c>.</summary>
    private static void CheckArtifacts(Check check)
    {
        foreach (var name in new[] { "report.md", "changes.patch", "verify.log" })
        {
            if (!File.Exists(Path.Combine(check.Dir, name)))
                check.Fail(ValidationCodes.MissingArtifact, $"Missing .ai-run/{name}");
        }
    }

    /// <summary>Bước 3 + 5: file đổi nằm trong files_scope, không thuộc mẫu cấm, và files_changed trong result cũng trong scope.</summary>
    private static void CheckScope(
        Check check,
        List<(string Status, string Path)>? changed,
        RunResult? result
    )
    {
        var input = check.Input;
        if (changed != null)
        {
            foreach (var (_, path) in changed)
            {
                if (input.EnforceScope && !GlobMatcher.IsMatchAny(input.FilesScope, path))
                    check.Fail(ValidationCodes.OutOfScope, $"File outside files_scope: {path}");
            }
            foreach (var (status, path) in changed)
            {
                if (status != "D" && GlobMatcher.IsMatchAny(ForbiddenPatterns, path))
                    check.Fail(
                        ValidationCodes.ForbiddenFile,
                        $"Forbidden file added or changed: {path}"
                    );
            }
        }

        if (result == null)
            return;
        foreach (var f in result.FilesChanged)
        {
            if (input.EnforceScope && !GlobMatcher.IsMatchAny(input.FilesScope, f.Path))
                check.Fail(
                    ValidationCodes.OutOfScope,
                    $"files_changed entry outside files_scope: {f.Path}"
                );
        }
    }

    /// <summary>Bước 4: changes.patch phải áp dụng được lên base commit (patch rỗng chỉ hợp lệ khi workspace không đổi).</summary>
    private async Task CheckPatchFileAsync(
        Check check,
        List<(string Status, string Path)>? changed,
        CancellationToken ct
    )
    {
        var baseCommit = check.Input.BaseCommit ?? string.Empty;
        var patchPath = Path.Combine(check.Dir, "changes.patch");
        if (!File.Exists(patchPath) || !CommitRegex.IsMatch(baseCommit))
            return;
        if (new FileInfo(patchPath).Length > 0)
            await CheckPatchAsync(check.Workspace, baseCommit, patchPath, check.Failures, ct);
        else if (changed is { Count: > 0 })
            check.Fail(
                ValidationCodes.PatchNotApplicable,
                "changes.patch is empty but the workspace has changes."
            );
    }

    private async Task<List<(string Status, string Path)>?> GetChangedFilesAsync(
        string ws,
        string baseCommit,
        List<ValidationFailure> failures,
        CancellationToken ct
    )
    {
        var files = new List<(string, string)>();

        var diff = await GitRunner.RunAsync(
            _options.GitExecutable,
            ws,
            new[] { "diff", "--name-status", "--no-renames", "-z", baseCommit, "--" },
            ct,
            _options.GitTimeoutSeconds
        );
        if (!diff.Ok)
        {
            failures.Add(new(ValidationCodes.GitError, $"git diff failed: {diff.StdErr.Trim()}"));
            return null;
        }
        var parts = diff.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i += 2)
            files.Add((parts[i].Trim(), parts[i + 1]));

        var untracked = await GitRunner.RunAsync(
            _options.GitExecutable,
            ws,
            new[] { "ls-files", "--others", "--exclude-standard", "-z" },
            ct,
            _options.GitTimeoutSeconds
        );
        if (!untracked.Ok)
        {
            failures.Add(
                new(ValidationCodes.GitError, $"git ls-files failed: {untracked.StdErr.Trim()}")
            );
            return null;
        }
        foreach (var p in untracked.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            files.Add(("A", p));

        return files
            .Where(f =>
                !(
                    f.Item2 == ArtifactDir
                    || f.Item2.StartsWith(ArtifactDir + "/", StringComparison.Ordinal)
                )
            )
            .DistinctBy(f => f.Item2)
            .ToList();
    }

    private async Task CheckPatchAsync(
        string ws,
        string baseCommit,
        string patchPath,
        List<ValidationFailure> failures,
        CancellationToken ct
    )
    {
        // Apply against a throw-away index built from the base commit; the working tree is never touched.
        var indexFile = Path.Combine(
            Path.GetTempPath(),
            "hrm-validate-" + Guid.NewGuid().ToString("N") + ".index"
        );
        var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = indexFile };
        try
        {
            var read = await GitRunner.RunAsync(
                _options.GitExecutable,
                ws,
                new[] { "read-tree", baseCommit },
                ct,
                _options.GitTimeoutSeconds,
                env
            );
            if (!read.Ok)
            {
                failures.Add(
                    new(ValidationCodes.GitError, $"git read-tree failed: {read.StdErr.Trim()}")
                );
                return;
            }
            var apply = await GitRunner.RunAsync(
                _options.GitExecutable,
                ws,
                new[] { "apply", "--cached", "--check", patchPath },
                ct,
                _options.GitTimeoutSeconds,
                env
            );
            if (!apply.Ok)
                failures.Add(
                    new(
                        ValidationCodes.PatchNotApplicable,
                        $"changes.patch does not apply to base commit: {apply.StdErr.Trim()}"
                    )
                );
        }
        finally
        {
            try
            {
                File.Delete(indexFile);
            }
            catch
            { /* best effort */
            }
        }
    }

    // ---- manual schema validation (mirrors director/result.schema.json) ----

    internal static List<string> ValidateSchema(JsonElement root, string expectedPackageId)
    {
        var e = new List<string>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            e.Add("root must be an object");
            return e;
        }

        var status = CheckHeader(root, expectedPackageId, e);
        CheckFilesChanged(root, e);
        var allVerificationPassed = CheckVerification(root, e);
        var allMet = CheckAcceptance(root, e);
        CheckModel(root, e);
        var blockerCount = CheckNotes(root, e);
        CheckUsage(root, e);

        if (status == "blocked" && blockerCount == 0)
            e.Add("status=blocked requires non-empty blockers");
        if (status == "completed")
        {
            if (!allVerificationPassed)
                e.Add("status=completed requires every verification.passed = true");
            if (!allMet)
                e.Add("status=completed requires every acceptance.met = true");
        }

        return e;
    }

    /// <summary>Kiểm tra các trường gốc (bắt buộc, phiên bản, package_id, status, summary); trả về status.</summary>
    private static string? CheckHeader(JsonElement root, string expectedPackageId, List<string> e)
    {
        string[] required =
        {
            "schema_version",
            "package_id",
            "status",
            "summary",
            "files_changed",
            "verification",
            "acceptance",
            "model",
            "blockers",
            "followups",
            "usage",
        };
        CheckObject(root, "", required, required, e);

        var schemaVersion = Str(root, "schema_version", e, "");
        if (schemaVersion != null && schemaVersion != "1.0")
            e.Add("schema_version must be \"1.0\"");

        var pkg = Str(root, "package_id", e, "");
        if (pkg != null)
        {
            if (!PackageIdRegex.IsMatch(pkg))
                e.Add("package_id has invalid characters");
            else if (pkg != expectedPackageId)
                e.Add($"package_id '{pkg}' does not match expected '{expectedPackageId}'");
        }

        var status = Str(root, "status", e, "");
        if (status != null && !Statuses.Contains(status))
            e.Add("status must be completed|blocked|failed");

        var summary = Str(root, "summary", e, "");
        if (summary != null && (summary.Length < 1 || summary.Length > 1000))
            e.Add("summary length must be 1..1000");
        return status;
    }

    private static void CheckFilesChanged(JsonElement root, List<string> e)
    {
        foreach (var item in Arr(root, "files_changed", e))
        {
            CheckObject(
                item,
                "files_changed[]",
                new[] { "path", "change" },
                new[] { "path", "change" },
                e
            );
            var path = Str(item, "path", e, "files_changed[]");
            if (path is { Length: 0 })
                e.Add("files_changed[].path must not be empty");
            var change = Str(item, "change", e, "files_changed[]");
            if (change != null && !Changes.Contains(change))
                e.Add("files_changed[].change must be added|modified|deleted");
        }
    }

    /// <summary>Kiểm tra từng mục verification; trả về true khi mọi mục đều <c>passed</c>.</summary>
    private static bool CheckVerification(JsonElement root, List<string> e)
    {
        var allPassed = true;
        foreach (var item in Arr(root, "verification", e))
        {
            string[] keys = { "command", "exit_code", "passed" };
            CheckObject(item, "verification[]", keys, keys, e);
            Str(item, "command", e, "verification[]");
            Int(item, "exit_code", e, "verification[]", null);
            var passed = Bool(item, "passed", e, "verification[]");
            if (passed != true)
                allPassed = false;
        }
        return allPassed;
    }

    /// <summary>Kiểm tra từng tiêu chí acceptance; trả về true khi mọi tiêu chí đều <c>met</c>.</summary>
    private static bool CheckAcceptance(JsonElement root, List<string> e)
    {
        var allMet = true;
        foreach (var item in Arr(root, "acceptance", e))
        {
            string[] keys = { "criterion", "met", "evidence" };
            CheckObject(item, "acceptance[]", keys, keys, e);
            Str(item, "criterion", e, "acceptance[]");
            var met = Bool(item, "met", e, "acceptance[]");
            Str(item, "evidence", e, "acceptance[]");
            if (met != true)
                allMet = false;
        }
        return allMet;
    }

    private static void CheckModel(JsonElement root, List<string> e)
    {
        if (!root.TryGetProperty("model", out var model))
            return;
        string[] keys = { "cli", "name", "tier" };
        if (!CheckObject(model, "model", keys, keys, e))
            return;
        Str(model, "cli", e, "model");
        Str(model, "name", e, "model");
        var tier = Str(model, "tier", e, "model");
        if (tier != null && !Tiers.Contains(tier))
            e.Add("model.tier must be T0..T4");
    }

    /// <summary>Kiểm tra blockers/followups phải là chuỗi; trả về số blocker.</summary>
    private static int CheckNotes(JsonElement root, List<string> e)
    {
        var blockerCount = 0;
        foreach (var b in Arr(root, "blockers", e))
        {
            blockerCount++;
            if (b.ValueKind != JsonValueKind.String)
                e.Add("blockers[] must be strings");
        }
        foreach (var f in Arr(root, "followups", e))
        {
            if (f.ValueKind != JsonValueKind.String)
                e.Add("followups[] must be strings");
        }
        return blockerCount;
    }

    private static void CheckUsage(JsonElement root, List<string> e)
    {
        if (!root.TryGetProperty("usage", out var usage))
            return;
        string[] keys = { "duration_ms", "input_tokens", "output_tokens" };
        if (!CheckObject(usage, "usage", keys, keys, e))
            return;
        foreach (var k in keys)
            Int(usage, k, e, "usage", 0);
    }

    private static bool CheckObject(
        JsonElement el,
        string name,
        string[] required,
        string[] allowed,
        List<string> e
    )
    {
        var label = name.Length == 0 ? "root" : name;
        if (el.ValueKind != JsonValueKind.Object)
        {
            e.Add($"{label} must be an object");
            return false;
        }
        foreach (var r in required)
            if (!el.TryGetProperty(r, out _))
                e.Add($"{label}: missing required property '{r}'");
        foreach (var p in el.EnumerateObject())
            if (!allowed.Contains(p.Name))
                e.Add($"{label}: unexpected property '{p.Name}'");
        return true;
    }

    private static string Prefix(string ctx) => ctx.Length == 0 ? "" : ctx + ".";

    private static string? Str(JsonElement el, string prop, List<string> e, string ctx)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var v))
            return null;
        if (v.ValueKind != JsonValueKind.String)
        {
            e.Add($"{Prefix(ctx)}{prop} must be a string");
            return null;
        }
        return v.GetString();
    }

    private static bool? Bool(JsonElement el, string prop, List<string> e, string ctx)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var v))
            return null;
        if (v.ValueKind is JsonValueKind.True)
            return true;
        if (v.ValueKind is JsonValueKind.False)
            return false;
        e.Add($"{Prefix(ctx)}{prop} must be a boolean");
        return null;
    }

    private static void Int(JsonElement el, string prop, List<string> e, string ctx, long? min)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var v))
            return;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var n))
        {
            e.Add($"{Prefix(ctx)}{prop} must be an integer");
            return;
        }
        if (min.HasValue && n < min.Value)
            e.Add($"{Prefix(ctx)}{prop} must be >= {min.Value}");
    }

    private static IEnumerable<JsonElement> Arr(JsonElement el, string prop, List<string> e)
    {
        if (!el.TryGetProperty(prop, out var v))
            return Array.Empty<JsonElement>();
        if (v.ValueKind != JsonValueKind.Array)
        {
            e.Add($"{prop} must be an array");
            return Array.Empty<JsonElement>();
        }
        return v.EnumerateArray().ToList();
    }
}
