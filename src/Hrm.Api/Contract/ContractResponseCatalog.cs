using Hrm.Api.Controllers;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Memory;
using Hrm.Application.Features.Notifications;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.Routing;
using Hrm.Application.Features.Schedules;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Contracts.Api;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Schedules;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using ReplayAllResult = Hrm.Application.Features.WorkRequests.Lifecycle.ReplayAllResult;
using ReplayResult = Hrm.Application.Features.WorkRequests.Lifecycle.ReplayResult;

namespace Hrm.Api.Contract;

/// <summary>Exhaustive public success metadata. Export fails for an undocumented action rather than emitting an empty object.</summary>
public static class ContractResponseCatalog
{
    public static (int Status, Type Type) Success(string controller, string action) =>
        (controller, action) switch
        {
            ("WorkRequests", "Create") => (201, typeof(CreatedWorkRequestResponse)),
            ("WorkRequests", "List") => (200, typeof(PagedResult<WorkRequestDto>)),
            ("WorkRequests", "GetById" or "GetResult") => (200, typeof(WorkRequestResultDto)),
            ("WorkRequests", "Cancel" or "Retry") => (202, typeof(AcceptedWorkRequest)),
            ("WorkRequests", "Events") => (200, typeof(string)),
            ("PlanPreview", "Preview" or "Get") => (200, typeof(PlanPreviewResult)),
            ("Projects", "List") => (200, typeof(PagedResult<ProjectDto>)),
            ("Projects", "ListMembers") => (200, typeof(PagedResult<ProjectMemberDto>)),
            ("Projects", "Create") => (201, typeof(ProjectDto)),
            ("Projects", "GetById" or "Update") => (200, typeof(ProjectDto)),
            ("Projects", "UpsertMember") => (200, typeof(ProjectMemberDto)),
            ("Projects", "RemoveMember") => (204, typeof(void)),
            ("ProjectMemory", "List") => (200, typeof(PagedResult<MemoryNoteDto>)),
            ("ProjectMemory", "Create") => (201, typeof(MemoryNoteDto)),
            ("ProjectMemory", "Get" or "Update" or "Approve") => (200, typeof(MemoryNoteDto)),
            ("Schedules", "List") => (200, typeof(PagedResult<Schedule>)),
            ("Schedules", "Runs") => (200, typeof(PagedResult<ScheduleRun>)),
            ("Schedules", "Templates") => (200, typeof(PagedResult<ScheduleTemplate>)),
            ("Schedules", "Create") => (201, typeof(Schedule)),
            ("Schedules", "Get" or "Patch") => (200, typeof(Schedule)),
            ("Schedules", "Delete") => (204, typeof(void)),
            ("Schedules", "RunNow") => (200, typeof(ScheduleRun)),
            ("NotificationSubscriptions", "List") => (
                200,
                typeof(PagedResult<NotificationSubscriptionDto>)
            ),
            ("NotificationSubscriptions", "ListDeliveries") => (
                200,
                typeof(PagedResult<NotificationDeliveryDto>)
            ),
            ("NotificationSubscriptions", "Create") => (
                201,
                typeof(CreatedNotificationSubscriptionDto)
            ),
            ("NotificationSubscriptions", "GetById") => (200, typeof(NotificationSubscriptionDto)),
            ("NotificationSubscriptions", "Redeliver") => (200, typeof(NotificationDeliveryDto)),
            ("NotificationSubscriptions", "Delete") => (204, typeof(void)),
            ("ReviewRounds", "List") => (200, typeof(PagedResult<ReviewRoundInfo>)),
            ("ReviewRounds", "Get" or "Approve" or "Reject" or "Cancel") => (
                200,
                typeof(ReviewRoundInfo)
            ),
            ("Approvals", "Get" or "Approve" or "Reject") => (200, typeof(ApprovalInfo)),
            ("DispatchReports", "Get") => (200, typeof(DispatchReportInfo)),
            ("PlanRuns", "Create") => (201, typeof(PlanRunDetailDto)),
            ("PlanRuns", "List") => (200, typeof(IReadOnlyList<PlanRunSummaryDto>)),
            (
                "PlanRuns",
                "Get"
                    or "UpdateDag"
                    or "Approve"
                    or "Reject"
                    or "Pause"
                    or "Resume"
                    or "Cancel"
                    or "RetryPackage"
                    or "SkipPackage"
                    or "Replan"
            ) => (200, typeof(PlanRunDetailDto)),
            ("PlanRuns", "GetDag") => (200, typeof(PlanRunDagDto)),
            ("PlanRuns", "Events") => (200, typeof(string)),
            ("PlanRuns", "ExportPackages") => (200, typeof(IReadOnlyList<PlanPackageFileDto>)),
            ("PlanRuns", "ImportPackages") => (200, typeof(PlanRunDetailDto)),
            ("Audit", "Query") => (200, typeof(PagedResult<AuditEntryDto>)),
            ("Index", "List") => (200, typeof(PagedResult<IndexJobDto>)),
            ("Index", "Create") => (202, typeof(IndexJobDto)),
            ("Index", "GetById") => (200, typeof(IndexJobDto)),
            ("Index", "State") => (200, typeof(IndexStateDto)),
            ("CodeSearch", "Query") => (200, typeof(IReadOnlyList<CodeSearchResult>)),
            ("Routing", "Report") => (200, typeof(RoutingReport)),
            ("Cost", "Cost") => (200, typeof(CostReport)),
            ("Cost", "ApproveBudget") => (202, typeof(BudgetApprovedResponse)),
            ("CostForecast", "Forecast") => (
                200,
                typeof(IReadOnlyList<Hrm.Application.Abstractions.Cost.CostForecastView>)
            ),
            ("CostForecast", "ListAlerts") => (
                200,
                typeof(PagedResult<Hrm.Application.Abstractions.Cost.CostAlertView>)
            ),
            ("CostForecast", "Acknowledge" or "Snooze" or "Resolve") => (
                200,
                typeof(Hrm.Application.Abstractions.Cost.CostAlertView)
            ),
            ("CostForecast", "ListBrakes") => (
                200,
                typeof(PagedResult<Hrm.Application.Abstractions.Cost.CostBrakeView>)
            ),
            ("CostForecast", "ReleaseBrake") => (
                200,
                typeof(Hrm.Application.Abstractions.Cost.CostBrakeView)
            ),
            ("CostForecast", "GetPolicy" or "SetPolicy") => (
                200,
                typeof(Hrm.Application.Abstractions.Cost.CostPolicyView)
            ),
            ("RunDiagnostics", "Transcript") => (200, typeof(TranscriptPage)),
            ("RunDiagnostics", "List") => (200, typeof(PagedResult<ArtifactInfo>)),
            ("RunDiagnostics", "Download") => (200, typeof(string)),
            ("AdminDlq", "List") => (200, typeof(IReadOnlyList<DeadLetterEntry>)),
            ("AdminDlq", "Replay") => (202, typeof(ReplayResult)),
            ("AdminDlq", "ReplayAll") => (200, typeof(ReplayAllResult)),
            ("AdminDlq", "Discard") => (204, typeof(void)),
            ("RocketChat" or "ChatAdmin", "Health") => (
                200,
                typeof(Hrm.Infrastructure.Chat.ChatHealth)
            ),
            ("RocketChat" or "ChatAdmin", "List") => (
                200,
                typeof(PagedResult<Hrm.Infrastructure.Chat.ChatBindingInfo>)
            ),
            ("RocketChat" or "ChatAdmin", "Get" or "Control" or "Reconnect") => (
                200,
                typeof(Hrm.Infrastructure.Chat.ChatBindingInfo)
            ),
            ("RocketChat" or "ChatAdmin", "Create") => (
                201,
                typeof(Hrm.Infrastructure.Chat.ChatBindingInfo)
            ),
            ("RocketChat" or "ChatAdmin", "Grants") => (
                200,
                typeof(IReadOnlyList<Hrm.Infrastructure.Chat.ChatGrantInfo>)
            ),
            ("RocketChat" or "ChatAdmin", "Grant") => (
                200,
                typeof(Hrm.Infrastructure.Chat.ChatGrantInfo)
            ),
            ("RocketChat" or "ChatAdmin", "Turns") => (
                200,
                typeof(PagedResult<Hrm.Infrastructure.Chat.ChatTurnInfo>)
            ),
            ("RocketChat" or "ChatAdmin", "Replies") => (
                200,
                typeof(PagedResult<Hrm.Infrastructure.Chat.ChatReplyInfo>)
            ),
            ("RocketChat" or "ChatAdmin", "ControlChannel") => (
                200,
                typeof(Hrm.Infrastructure.Chat.ChatChannelControlResult)
            ),
            ("RocketChat" or "ChatAdmin", "SubjectGrants") => (
                200,
                typeof(IReadOnlyList<Hrm.Infrastructure.Chat.ChatSubjectGrantInfo>)
            ),
            (
                "RocketChat"
                    or "ChatAdmin"
                    or "ChatAdminBase",
                "Disconnect"
                    or "Revoke"
                    or "Reset"
                    or "Resolve"
            ) => (204, typeof(void)),
            ("Version", "Get") => (200, typeof(VersionResponse)),
            ("IssueWebhooks", "GitHub" or "Jira") => (202, typeof(WebhookAcceptedResponse)),
            ("ChatEvents", "Receive") => (200, typeof(void)),
            _ => throw new InvalidOperationException(
                $"Missing public response metadata: {controller}.{action}."
            ),
        };

    public static bool IsPaged(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(PagedResult<>);

    public static readonly int[] ErrorStatuses =
    [
        400,
        401,
        403,
        404,
        405,
        409,
        413,
        415,
        422,
        429,
        500,
        503,
    ];
}

public sealed class ContractMetadataConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var controller in application.Controllers)
        {
            foreach (var action in controller.Actions)
            {
                var (status, type) = ContractResponseCatalog.Success(
                    controller.ControllerName,
                    action.ActionName
                );
                action.Filters.Add(new ProducesResponseTypeAttribute(type, status));
                foreach (var error in ContractResponseCatalog.ErrorStatuses)
                    action.Filters.Add(
                        new ProducesResponseTypeAttribute(typeof(ApiProblem), error)
                    );
            }
        }
    }
}
