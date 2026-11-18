using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;

namespace Hrm.Application.Features.Schedules;

public static class ScheduleExecutionPolicy
{
    public static EffectiveProjectSettings? Apply(
        WorkRequest request,
        EffectiveProjectSettings? settings
    )
    {
        if (request.ScheduleId == null)
            return settings;
        if (
            settings == null
            || !settings.OpenPullRequest
            || string.IsNullOrWhiteSpace(settings.GitProvider)
        )
            throw new ProjectConfigurationException(
                "Scheduled execution requires configured draft PR publishing."
            );
        return settings with { RequireHumanApproval = true };
    }
}
