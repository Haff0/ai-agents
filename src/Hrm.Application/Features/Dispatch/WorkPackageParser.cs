using System.Text;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Features.Dispatch;

public sealed record WorkPackageParseResult(
    WorkPackage? Package,
    IReadOnlyList<PackageIssue> Issues
)
{
    public bool Ok => Package is not null && Issues.All(i => !i.IsError);
}

/// <summary>
/// Đọc một file work package (<c>director/work-package-template.md</c>): front-matter YAML + thân Markdown.
/// Chỉ hỗ trợ tập con YAML mà mẫu dùng: <c>khoá: giá trị</c>, danh sách <c>[a, b]</c> hoặc từng dòng <c>- mục</c>,
/// chuỗi có/không nháy, chú thích <c>#</c>. Không phụ thuộc thư viện YAML (repo build tái lập, plan 019).
/// Cấu trúc lồng nhau/đa dòng bị báo lỗi chứ không đoán.
/// </summary>
public static class WorkPackageParser
{
    private static readonly Regex IdRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );
    private static readonly Regex CliRegex = new(
        @"^[a-z0-9][a-z0-9_-]{0,31}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly string[] KnownKeys =
    {
        "id",
        "plan",
        "title",
        "role",
        "tier",
        "routing_source",
        "cli",
        "depends_on",
        "files_scope",
        "read_scope",
        "branch",
        "timeout_minutes",
        "candidates",
        "repo_alias",
    };

    private static readonly string[] RoutingSources = { "rule", "triage", "fallback", "manual" };

    public const int MaxTimeoutMinutes = 240;

    /// <param name="source">Tên nguồn (đường dẫn file) để ghi vào lỗi.</param>
    /// <param name="expectedPlan">Plan mà thư mục chứa file thuộc về; khác với <c>plan:</c> trong file ⇒ lỗi.</param>
    public static WorkPackageParseResult Parse(
        string text,
        string source,
        string? expectedPlan = null
    )
    {
        var issues = new List<PackageIssue>();
        if (!TrySplit(text ?? string.Empty, out var frontMatter, out var body))
        {
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.FrontMatter,
                    "Thiếu front-matter: file phải mở đầu bằng dòng '---' và đóng bằng '---'.",
                    null,
                    source
                )
            );
            return new WorkPackageParseResult(null, issues);
        }

        var reader = new FieldReader(ParseYaml(frontMatter, issues, source), issues, source);
        reader.WarnUnknownKeys();
        var fields = reader.ReadFields(expectedPlan, body);
        return new WorkPackageParseResult(reader.Create(fields), issues);
    }

    /// <summary>Giá trị các khoá front-matter sau khi kiểm tra; lỗi nằm trong danh sách issues của reader.</summary>
    private sealed record PackageFields(
        string? Id,
        string? Plan,
        string? Title,
        string? Role,
        string? Tier,
        string? Cli,
        List<string> DependsOn,
        List<string> FilesScope,
        List<string> ReadScope,
        string? ExpectedBranch,
        int Timeout,
        string Body,
        string? RoutingSource,
        int Candidates
    );

    /// <summary>Đọc và kiểm tra từng khoá front-matter, ghi lỗi theo đúng thứ tự khai báo của mẫu.</summary>
    private sealed class FieldReader(
        Dictionary<string, object> map,
        List<PackageIssue> issues,
        string source
    )
    {
        public void Error(string code, string message, string? id = null) =>
            issues.Add(new PackageIssue(IssueSeverity.Error, code, message, id, source));

        public void WarnUnknownKeys()
        {
            foreach (var key in map.Keys.Where(k => !KnownKeys.Contains(k, StringComparer.Ordinal)))
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Warning,
                        PackageIssueCodes.UnknownField,
                        $"Khoá '{key}' không được hệ thống dùng.",
                        null,
                        source
                    )
                );
        }

        public PackageFields ReadFields(string? expectedPlan, string body)
        {
            var id = ReadId();
            var plan = ReadPlan(id, expectedPlan);
            CheckRepoAlias(id);
            var title = ReadTitle(id);
            var role = ReadRole(id);
            var tier = ReadTier(id);
            CheckTierAgainstRole(tier.Parsed, role, id);
            var routingSource = ReadRoutingSource(id);
            var cli = ReadCli(id);
            var dependsOn = ReadDependsOn(id);
            var (filesScope, readScope) = ReadScopes(role, id);
            var expectedBranch = id is not null && plan is not null ? $"ai/{plan}/{id}" : null;
            CheckBranch(expectedBranch, id);
            var timeout = ReadTimeout(id);
            var candidates = ReadCandidates(id);
            var trimmedBody = ReadBody(body, id);
            return new PackageFields(
                id,
                plan,
                title,
                role,
                tier.Text,
                cli,
                dependsOn,
                filesScope,
                readScope,
                expectedBranch,
                timeout,
                trimmedBody,
                routingSource,
                candidates
            );
        }

        public WorkPackage? Create(PackageFields fields)
        {
            if (
                issues.Any(i => i.IsError)
                || fields.Id is not { } id
                || fields.Plan is not { } plan
                || fields.Title is not { } title
                || fields.Role is not { } role
            )
                return null;

            return new WorkPackage(
                id,
                plan,
                title,
                role,
                fields.Tier,
                fields.Cli,
                fields.DependsOn,
                fields.FilesScope,
                fields.ReadScope,
                fields.ExpectedBranch!,
                fields.Timeout,
                fields.Body,
                fields.RoutingSource,
                fields.Candidates,
                Scalar("repo_alias")
            );
        }

        public string? Scalar(string key)
        {
            if (!map.TryGetValue(key, out var value))
                return null;
            if (value is string s)
                return s.Length == 0 ? null : s;
            if (value is List<string> { Count: 0 })
                return null;
            Error(
                PackageIssueCodes.InvalidField,
                $"'{key}' phải là một giá trị đơn, không phải danh sách."
            );
            return null;
        }

        public IReadOnlyList<string> List(string key)
        {
            if (!map.TryGetValue(key, out var value))
                return Array.Empty<string>();
            if (value is List<string> list)
                return list;
            if (value is string { Length: > 0 } s)
                return new[] { s };
            return Array.Empty<string>();
        }

        private string? ReadId()
        {
            var id = Scalar("id");
            if (id is null)
                Error(PackageIssueCodes.MissingField, "Thiếu 'id'.");
            else if (
                !IdRegex.IsMatch(id)
                || id.EndsWith(".lock", StringComparison.Ordinal)
                || id.Contains("..")
            )
                Error(
                    PackageIssueCodes.InvalidField,
                    $"'id' không hợp lệ: '{id}' (chữ, số, '.', '_', '-', tối đa 64 ký tự, không chứa '..')."
                );
            return id;
        }

        private string? ReadPlan(string? id, string? expectedPlan)
        {
            var plan = Scalar("plan");
            if (plan is null)
                Error(PackageIssueCodes.MissingField, "Thiếu 'plan'.", id);
            else if (!IdRegex.IsMatch(plan) || plan.Contains(".."))
                Error(PackageIssueCodes.InvalidField, $"'plan' không hợp lệ: '{plan}'.", id);
            else if (
                expectedPlan is not null
                && !string.Equals(plan, expectedPlan, StringComparison.Ordinal)
            )
                Error(
                    PackageIssueCodes.PlanMismatch,
                    $"'plan: {plan}' không khớp thư mục plan '{expectedPlan}'.",
                    id
                );
            return plan;
        }

        private void CheckRepoAlias(string? id)
        {
            if (
                Scalar("repo_alias") is { } repoAlias
                && !Regex.IsMatch(repoAlias, "^[a-z][a-z0-9-]{0,31}$")
            )
                Error(PackageIssueCodes.InvalidField, "Invalid repo_alias.", id);
        }

        private string? ReadTitle(string? id)
        {
            var title = Scalar("title");
            if (title is null)
                Error(PackageIssueCodes.MissingField, "Thiếu 'title'.", id);
            else if (title.Length > 200)
                Error(PackageIssueCodes.InvalidField, "'title' dài quá 200 ký tự.", id);
            return title;
        }

        private string? ReadRole(string? id)
        {
            var role = Scalar("role");
            if (role is null)
                Error(PackageIssueCodes.MissingField, "Thiếu 'role'.", id);
            else if (!PackageRoles.IsKnown(role))
                Error(
                    PackageIssueCodes.InvalidField,
                    $"'role: {role}' không có trong director/roles.md ({string.Join(", ", PackageRoles.All)}).",
                    id
                );
            return role;
        }

        private (string? Text, ModelTier? Parsed) ReadTier(string? id)
        {
            var tier = Scalar("tier");
            if (tier is null)
                return (null, null);
            if (
                Enum.TryParse<ModelTier>(tier, ignoreCase: false, out var t)
                && Enum.IsDefined(t)
                && tier.Length == 2
            )
                return (tier, t);
            Error(PackageIssueCodes.InvalidField, $"'tier: {tier}' phải là T0..T4.", id);
            return (tier, null);
        }

        private void CheckTierAgainstRole(ModelTier? parsedTier, string? role, string? id)
        {
            if (
                parsedTier is { } declared
                && PackageRoles.IsKnown(role)
                && declared < PackageRoles.MinTier(role)
            )
                Error(
                    PackageIssueCodes.TierBelowRole,
                    $"role '{role}' yêu cầu tier tối thiểu {PackageRoles.MinTier(role)}, package khai báo {declared}.",
                    id
                );
        }

        private string? ReadRoutingSource(string? id)
        {
            var routingSource = Scalar("routing_source");
            if (
                routingSource is not null
                && !RoutingSources.Contains(routingSource, StringComparer.Ordinal)
            )
                Error(
                    PackageIssueCodes.InvalidField,
                    $"'routing_source: {routingSource}' phải là {string.Join(" | ", RoutingSources)}.",
                    id
                );
            return routingSource;
        }

        private string? ReadCli(string? id)
        {
            var cli = Scalar("cli");
            if (cli is not null && !CliRegex.IsMatch(cli))
                Error(
                    PackageIssueCodes.InvalidField,
                    $"'cli: {cli}' không hợp lệ (chữ thường, số, '_', '-').",
                    id
                );
            return cli;
        }

        private List<string> ReadDependsOn(string? id)
        {
            var dependsOn = new List<string>();
            foreach (var dep in List("depends_on"))
            {
                if (!IdRegex.IsMatch(dep))
                    Error(
                        PackageIssueCodes.InvalidField,
                        $"'depends_on' chứa id không hợp lệ: '{dep}'.",
                        id
                    );
                else if (!dependsOn.Contains(dep, StringComparer.Ordinal))
                    dependsOn.Add(dep);
            }
            return dependsOn;
        }

        private (List<string> FilesScope, List<string> ReadScope) ReadScopes(
            string? role,
            string? id
        )
        {
            var filesScope = NormalizeGlobs(List("files_scope"), "files_scope", id, Error);
            var readScope = NormalizeGlobs(List("read_scope"), "read_scope", id, Error);
            if (
                filesScope.Count == 0
                && role is not null
                && PackageRoles.IsKnown(role)
                && !PackageRoles.IsReadOnly(role)
            )
                Error(
                    PackageIssueCodes.MissingField,
                    $"role '{role}' ghi file nên 'files_scope' không được rỗng.",
                    id
                );
            return (filesScope, readScope);
        }

        private void CheckBranch(string? expectedBranch, string? id)
        {
            var branch = Scalar("branch");
            if (
                branch is not null
                && expectedBranch is not null
                && !string.Equals(branch, expectedBranch, StringComparison.Ordinal)
            )
                Error(
                    PackageIssueCodes.BranchMismatch,
                    $"'branch: {branch}' phải là '{expectedBranch}'.",
                    id
                );
        }

        private int ReadTimeout(string? id)
        {
            var timeout = 0;
            var timeoutText = Scalar("timeout_minutes");
            if (
                timeoutText is not null
                && (
                    !int.TryParse(
                        timeoutText,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out timeout
                    )
                    || timeout < 1
                    || timeout > MaxTimeoutMinutes
                )
            )
                Error(
                    PackageIssueCodes.InvalidField,
                    $"'timeout_minutes: {timeoutText}' phải là số nguyên 1..{MaxTimeoutMinutes}.",
                    id
                );
            return timeout;
        }

        private int ReadCandidates(string? id)
        {
            var candidates = 1;
            if (
                Scalar("candidates") is { } count
                && (!int.TryParse(count, out candidates) || candidates is < 1 or > 3)
            )
                Error(PackageIssueCodes.InvalidField, "'candidates' phải là số nguyên 1..3.", id);
            return candidates;
        }

        private string ReadBody(string body, string? id)
        {
            var trimmedBody = body.Trim();
            if (trimmedBody.Length == 0)
                Error(
                    PackageIssueCodes.MissingField,
                    "Thân package rỗng: phải có Mục tiêu, Việc phải làm và Kiểm chứng.",
                    id
                );
            return trimmedBody;
        }
    }

    private static List<string> NormalizeGlobs(
        IReadOnlyList<string> raw,
        string field,
        string? id,
        Action<string, string, string?> error
    )
    {
        var result = new List<string>();
        foreach (var item in raw)
        {
            var glob = item.Trim().Replace('\\', '/');
            while (glob.StartsWith("./", StringComparison.Ordinal))
                glob = glob[2..];

            if (glob.Length == 0)
            {
                error(PackageIssueCodes.InvalidField, $"'{field}' có mục rỗng.", id);
                continue;
            }

            if (
                glob.StartsWith('/')
                || (glob.Length >= 2 && char.IsLetter(glob[0]) && glob[1] == ':')
            )
            {
                error(
                    PackageIssueCodes.InvalidField,
                    $"'{field}': '{item}' phải là đường dẫn tương đối gốc repo.",
                    id
                );
                continue;
            }

            if (glob.Split('/').Any(seg => seg == ".."))
            {
                error(
                    PackageIssueCodes.InvalidField,
                    $"'{field}': '{item}' không được chứa '..'.",
                    id
                );
                continue;
            }

            if (!result.Contains(glob, StringComparer.Ordinal))
                result.Add(glob);
        }

        return result;
    }

    private static bool TrySplit(string text, out List<string> frontMatter, out string body)
    {
        frontMatter = new List<string>();
        body = string.Empty;

        var lines = text.TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var start = 0;
        while (start < lines.Length && lines[start].Trim().Length == 0)
            start++;
        if (start >= lines.Length || lines[start].TrimEnd() != "---")
            return false;

        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].TrimEnd() == "---")
            {
                body = string.Join('\n', lines.Skip(i + 1));
                return true;
            }

            frontMatter.Add(lines[i]);
        }

        return false;
    }

    private static Dictionary<string, object> ParseYaml(
        List<string> lines,
        List<PackageIssue> issues,
        string source
    )
    {
        var reader = new YamlReader(issues, source);
        foreach (var raw in lines)
            reader.ReadLine(raw);
        return reader.Map;
    }

    /// <summary>Đọc từng dòng front-matter thành bản đồ khoá → chuỗi hoặc danh sách phẳng; dòng lạ thành lỗi YAML.</summary>
    private sealed class YamlReader(List<PackageIssue> issues, string source)
    {
        private List<string>? _openList;

        public Dictionary<string, object> Map { get; } = new(StringComparer.Ordinal);

        public void ReadLine(string raw)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
                return;

            if (trimmed == "-" || trimmed.StartsWith("- ", StringComparison.Ordinal))
                ReadListItem(trimmed);
            else if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t'))
                Error($"Nội dung thụt lề/lồng nhau không được hỗ trợ: '{trimmed}'.");
            else
                ReadKeyValue(raw, trimmed);
        }

        private void ReadListItem(string trimmed)
        {
            if (_openList is null)
            {
                Error($"Mục danh sách không thuộc khoá nào: '{trimmed}'.");
                return;
            }

            var item = Unquote(StripComment(trimmed[1..]).Trim());
            if (item.Length > 0 && item[0] is '{' or '[')
                Error($"Mục danh sách lồng nhau không được hỗ trợ: '{trimmed}'.");
            else if (item.Length > 0)
                _openList.Add(item);
        }

        private void ReadKeyValue(string raw, string trimmed)
        {
            var colon = raw.IndexOf(':');
            if (colon <= 0)
            {
                Error($"Dòng không phải 'khoá: giá trị': '{trimmed}'.");
                _openList = null;
                return;
            }

            var key = raw[..colon].Trim();
            var value = StripComment(raw[(colon + 1)..]).Trim();
            _openList = null;

            if (Map.ContainsKey(key))
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        PackageIssueCodes.DuplicateField,
                        $"Khoá '{key}' khai báo hai lần.",
                        null,
                        source
                    )
                );
            else
                StoreValue(key, value);
        }

        private void StoreValue(string key, string value)
        {
            if (value.Length == 0)
            {
                var list = new List<string>();
                Map[key] = list;
                _openList = list;
            }
            else if (value[0] == '[')
            {
                if (value[^1] != ']')
                    Error($"Danh sách inline của '{key}' phải đóng trên cùng một dòng.");
                else
                    Map[key] = SplitInline(value[1..^1]);
            }
            else if (value[0] is '|' or '>' or '{' or '&' or '*' or '!')
            {
                Error(
                    $"Kiểu YAML của '{key}' không được hỗ trợ (chỉ chuỗi, số và danh sách phẳng)."
                );
            }
            else
            {
                Map[key] = Unquote(value);
            }
        }

        private void Error(string message) =>
            issues.Add(
                new PackageIssue(IssueSeverity.Error, PackageIssueCodes.Yaml, message, null, source)
            );
    }

    /// <summary>Bỏ chú thích ' #...' (hoặc '#' ở đầu) nằm ngoài dấu nháy.</summary>
    private static string StripComment(string value)
    {
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '"' && !inSingle && (i == 0 || value[i - 1] != '\\'))
                inDouble = !inDouble;
            else if (c == '\'' && !inDouble)
                inSingle = !inSingle;
            else if (
                c == '#'
                && !inSingle
                && !inDouble
                && (i == 0 || char.IsWhiteSpace(value[i - 1]))
            )
                return value[..i];
        }

        return value;
    }

    private static List<string> SplitInline(string inner)
    {
        var items = new List<string>();
        var current = new StringBuilder();
        var inSingle = false;
        var inDouble = false;
        foreach (var c in inner)
        {
            if (c == '"' && !inSingle)
                inDouble = !inDouble;
            else if (c == '\'' && !inDouble)
                inSingle = !inSingle;

            if (c == ',' && !inSingle && !inDouble)
            {
                AddItem();
                continue;
            }

            current.Append(c);
        }

        AddItem();
        return items;

        void AddItem()
        {
            var item = Unquote(current.ToString().Trim());
            if (item.Length > 0)
                items.Add(item);
            current.Clear();
        }
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value[1..^1].Replace("''", "'");
        return value;
    }
}
