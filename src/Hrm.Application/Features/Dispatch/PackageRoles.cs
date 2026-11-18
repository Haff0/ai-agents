using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Features.Dispatch;

/// <summary>Vai trò của package (director/roles.md) và quy tắc đi kèm.</summary>
public static class PackageRoles
{
    public const string EngineeringDirector = "engineering-director";
    public const string Planner = "planner";
    public const string Triage = "triage";
    public const string Implementer = "implementer";
    public const string CliRunnerDev = "cli-runner-dev";
    public const string Reviewer = "reviewer";
    public const string Integrator = "integrator";

    public static readonly IReadOnlyList<string> All = new[]
    {
        EngineeringDirector,
        Planner,
        Triage,
        Implementer,
        CliRunnerDev,
        Reviewer,
        Integrator,
    };

    public static bool IsKnown(string? role) =>
        role is not null && All.Contains(role, StringComparer.Ordinal);

    /// <summary>Tier tối thiểu của role (cột "Tier tối thiểu" trong director/roles.md); implementer/reviewer theo triage/package.</summary>
    public static ModelTier MinTier(string? role) =>
        role switch
        {
            EngineeringDirector or Planner or Integrator => ModelTier.T3,
            CliRunnerDev => ModelTier.T2,
            _ => ModelTier.T0,
        };

    /// <summary>Role không ghi file nào (files_scope có thể rỗng; mọi thay đổi file đều bị coi là ngoài phạm vi).</summary>
    public static bool IsReadOnly(string? role) => role is Triage or Reviewer;

    /// <summary>Package có code/tài liệu thay đổi phải qua review gate; review của reviewer thì không tự review lại.</summary>
    public static bool RequiresReview(string? role) => !IsReadOnly(role);
}
