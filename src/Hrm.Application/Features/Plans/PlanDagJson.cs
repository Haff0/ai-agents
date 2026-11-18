using System.Text.Json;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Features.Dispatch;

namespace Hrm.Application.Features.Plans;

/// <summary>JSON ổn định của DAG: sắp theo id để cùng nội dung cho cùng băm snapshot.</summary>
public static class PlanDagJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static string Serialize(IEnumerable<WorkPackage> packages) =>
        JsonSerializer.Serialize(
            packages.OrderBy(p => p.Id, StringComparer.Ordinal).ToList(),
            Options
        );

    public static IReadOnlyList<WorkPackage> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<WorkPackage>>(json, Options) ?? [];

    public static string SerializeIssues(IEnumerable<PackageIssue> issues) =>
        JsonSerializer.Serialize(issues.ToList(), Options);
}
