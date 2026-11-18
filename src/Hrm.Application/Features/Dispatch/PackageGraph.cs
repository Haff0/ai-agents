using Hrm.Application.Abstractions.Dispatch;

namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Đồ thị phụ thuộc (DAG) của các package trong một plan. Dựng một lần; <see cref="Issues"/> liệt kê mọi lỗi
/// (id trùng, phụ thuộc không tồn tại, tự phụ thuộc, vòng, scope chồng lấn giữa package có thể chạy song song).
/// Chỉ khi <see cref="IsValid"/> mới được đưa vào scheduler.
/// </summary>
public sealed class PackageGraph
{
    private readonly Dictionary<string, WorkPackage> _byId;
    private readonly Dictionary<string, HashSet<string>> _ancestors;

    private PackageGraph(
        IReadOnlyList<WorkPackage> ordered,
        Dictionary<string, WorkPackage> byId,
        Dictionary<string, HashSet<string>> ancestors,
        IReadOnlyList<PackageIssue> issues
    )
    {
        Packages = ordered;
        _byId = byId;
        _ancestors = ancestors;
        Issues = issues;
    }

    /// <summary>Theo thứ tự topo ổn định (package không phụ thuộc nhau giữ thứ tự khai báo). Rỗng nếu đồ thị có vòng.</summary>
    public IReadOnlyList<WorkPackage> Packages { get; }

    public IReadOnlyList<PackageIssue> Issues { get; }

    public bool IsValid => Packages.Count > 0 && Issues.All(i => !i.IsError);

    public string? PlanId => Packages.Count > 0 ? Packages[0].PlanId : null;

    public WorkPackage? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>Mọi package phải xong trước <paramref name="id"/> (bắc cầu).</summary>
    public IReadOnlySet<string> AncestorsOf(string id) =>
        _ancestors.TryGetValue(id, out var set) ? set : new HashSet<string>();

    /// <summary>Một trong hai là tổ tiên của bên kia ⇒ chắc chắn không chạy song song.</summary>
    public bool AreOrdered(string a, string b) =>
        AncestorsOf(a).Contains(b) || AncestorsOf(b).Contains(a);

    /// <summary>Các tầng topo: tầng k gồm package có đường phụ thuộc dài nhất tới nó là k. Dùng để vẽ/duyệt DAG.</summary>
    public IReadOnlyList<IReadOnlyList<WorkPackage>> Levels()
    {
        var level = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in Packages)
        {
            level[p.Id] =
                p.DependsOn.Count == 0 ? 0 : p.DependsOn.Max(d => level.GetValueOrDefault(d)) + 1;
        }

        return Packages
            .GroupBy(p => level[p.Id])
            .OrderBy(g => g.Key)
            .Select(g => (IReadOnlyList<WorkPackage>)g.ToList())
            .ToList();
    }

    /// <param name="rejectScopeOverlap">
    /// true (mặc định): hai package không có quan hệ tổ tiên mà scope chồng lấn là LỖI (Director phải thêm depends_on).
    /// false: chỉ cảnh báo; scheduler vẫn không bao giờ chạy chúng song song.
    /// </param>
    public static PackageGraph Build(
        IEnumerable<WorkPackage> packages,
        bool rejectScopeOverlap = true
    )
    {
        ArgumentNullException.ThrowIfNull(packages);
        var list = packages.ToList();
        var issues = new List<PackageIssue>();
        var byId = new Dictionary<string, WorkPackage>(StringComparer.Ordinal);

        if (list.Count == 0)
        {
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.NoPackages,
                    "Plan không có package nào."
                )
            );
            return Invalid(byId, issues);
        }

        AddStructureIssues(list, byId, issues);
        if (issues.Any(i => i.IsError))
            return Invalid(byId, issues);

        var sorted = TopologicalOrder(list, byId, issues);
        if (sorted is null)
            return Invalid(byId, issues);

        var ancestors = AncestorsByPackage(sorted);
        AddScopeOverlapIssues(sorted, ancestors, rejectScopeOverlap, issues);
        return new PackageGraph(sorted, byId, ancestors, issues);
    }

    private static PackageGraph Invalid(
        Dictionary<string, WorkPackage> byId,
        IReadOnlyList<PackageIssue> issues
    ) => new(Array.Empty<WorkPackage>(), byId, new(), issues);

    private static void AddStructureIssues(
        List<WorkPackage> list,
        Dictionary<string, WorkPackage> byId,
        List<PackageIssue> issues
    )
    {
        foreach (var p in list)
        {
            if (!byId.TryAdd(p.Id, p))
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        PackageIssueCodes.DuplicateId,
                        $"Id '{p.Id}' trùng.",
                        p.Id
                    )
                );
        }

        foreach (var plan in list.Select(p => p.PlanId).Distinct(StringComparer.Ordinal).Skip(1))
            issues.Add(
                new PackageIssue(
                    IssueSeverity.Error,
                    PackageIssueCodes.PlanMismatch,
                    $"Các package thuộc nhiều plan khác nhau (gặp '{plan}')."
                )
            );

        foreach (var p in byId.Values)
            AddDependencyIssues(p, byId, issues);
    }

    private static void AddDependencyIssues(
        WorkPackage p,
        Dictionary<string, WorkPackage> byId,
        List<PackageIssue> issues
    )
    {
        foreach (var dep in p.DependsOn)
        {
            if (string.Equals(dep, p.Id, StringComparison.Ordinal))
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        PackageIssueCodes.SelfDependency,
                        "Package phụ thuộc chính nó.",
                        p.Id
                    )
                );
            else if (!byId.ContainsKey(dep))
                issues.Add(
                    new PackageIssue(
                        IssueSeverity.Error,
                        PackageIssueCodes.UnknownDependency,
                        $"Phụ thuộc '{dep}' không tồn tại trong plan.",
                        p.Id
                    )
                );
        }
    }

    // Kahn: giữ thứ tự khai báo giữa các package sẵn sàng cùng lúc. Null (kèm issue) khi có vòng.
    private static List<WorkPackage>? TopologicalOrder(
        List<WorkPackage> list,
        Dictionary<string, WorkPackage> byId,
        List<PackageIssue> issues
    )
    {
        var order = list.Select((p, index) => (p.Id, index))
            .ToDictionary(x => x.Id, x => x.index, StringComparer.Ordinal);
        var indegree = byId.Values.ToDictionary(
            p => p.Id,
            p => p.DependsOn.Distinct(StringComparer.Ordinal).Count(),
            StringComparer.Ordinal
        );
        var dependents = DependentsByPackage(byId);

        var ready = new SortedSet<(int Index, string Id)>(
            indegree.Where(kv => kv.Value == 0).Select(kv => (order[kv.Key], kv.Key))
        );
        var sorted = new List<WorkPackage>();
        while (ready.Count > 0)
        {
            var next = ready.Min;
            ready.Remove(next);
            sorted.Add(byId[next.Id]);
            foreach (var child in dependents[next.Id])
            {
                if (--indegree[child] == 0)
                    ready.Add((order[child], child));
            }
        }

        if (sorted.Count == byId.Count)
            return sorted;

        issues.Add(CycleIssue(byId, indegree));
        return null;
    }

    private static PackageIssue CycleIssue(
        Dictionary<string, WorkPackage> byId,
        Dictionary<string, int> indegree
    )
    {
        var cycle = FindCycle(
            byId,
            indegree
                .Where(kv => kv.Value > 0)
                .Select(kv => kv.Key)
                .ToHashSet(StringComparer.Ordinal)
        );
        return new PackageIssue(
            IssueSeverity.Error,
            PackageIssueCodes.Cycle,
            $"Vòng phụ thuộc: {string.Join(" -> ", cycle)}."
        );
    }

    private static Dictionary<string, List<string>> DependentsByPackage(
        Dictionary<string, WorkPackage> byId
    )
    {
        var dependents = byId.Keys.ToDictionary(
            k => k,
            _ => new List<string>(),
            StringComparer.Ordinal
        );
        foreach (var p in byId.Values)
        {
            foreach (var dep in p.DependsOn.Distinct(StringComparer.Ordinal))
                dependents[dep].Add(p.Id);
        }
        return dependents;
    }

    private static Dictionary<string, HashSet<string>> AncestorsByPackage(List<WorkPackage> sorted)
    {
        var ancestors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var p in sorted)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dep in p.DependsOn)
            {
                set.Add(dep);
                set.UnionWith(ancestors[dep]);
            }

            ancestors[p.Id] = set;
        }
        return ancestors;
    }

    private static void AddScopeOverlapIssues(
        List<WorkPackage> sorted,
        Dictionary<string, HashSet<string>> ancestors,
        bool rejectScopeOverlap,
        List<PackageIssue> issues
    )
    {
        for (var i = 0; i < sorted.Count; i++)
        {
            for (var j = i + 1; j < sorted.Count; j++)
            {
                var a = sorted[i];
                var b = sorted[j];
                if (ancestors[a.Id].Contains(b.Id) || ancestors[b.Id].Contains(a.Id))
                    continue;
                if (PackageScopes.FirstOverlap(a.FilesScope, b.FilesScope) is not { } overlap)
                    continue;

                issues.Add(
                    new PackageIssue(
                        rejectScopeOverlap ? IssueSeverity.Error : IssueSeverity.Warning,
                        PackageIssueCodes.ScopeOverlap,
                        $"'{a.Id}' và '{b.Id}' có thể chạy song song nhưng files_scope chồng lấn ('{overlap.A}' / '{overlap.B}'); thêm depends_on để tuần tự hoá hoặc tách scope.",
                        a.Id
                    )
                );
            }
        }
    }

    private static List<string> FindCycle(
        Dictionary<string, WorkPackage> byId,
        HashSet<string> candidates
    )
    {
        // Mọi nút còn lại đều nằm trên vòng hoặc ở hạ nguồn của vòng; đi ngược theo phụ thuộc cho tới khi gặp lại một nút.
        var start = candidates.OrderBy(x => x, StringComparer.Ordinal).First();
        var path = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var current = start;
        while (!seen.ContainsKey(current))
        {
            seen[current] = path.Count;
            path.Add(current);
            current = byId[current].DependsOn.First(candidates.Contains);
        }

        var cycle = path.Skip(seen[current]).ToList();
        cycle.Add(current);
        return cycle;
    }
}
