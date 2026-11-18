using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Application.Features.WorkRequests.GetWorkRequest;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Tasks;

namespace Hrm.Tests.Cli;

/// <summary>
/// Canh lệch giữa DTO của server và hợp đồng client (Hrm.Contracts): đổi một bên mà quên bên kia sẽ làm test này đỏ.
/// </summary>
public class ContractTests
{
    // Cấu hình giống AddControllers().AddJsonOptions(...JsonStringEnumConverter) trong Hrm.Api.
    private static readonly JsonSerializerOptions ServerJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions ClientJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void WorkRequestState_MatchesDomainStatus_NameAndOrder()
    {
        var domain = Enum.GetValues<WorkRequestStatus>().Select(s => (s.ToString(), (int)s));
        var contract = Enum.GetValues<WorkRequestState>().Select(s => (s.ToString(), (int)s));

        Assert.Equal(domain, contract);
    }

    [Fact]
    public void ServerResultDto_DeserializesIntoClientDetail()
    {
        var id = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var started = new DateTime(2026, 10, 10, 1, 2, 3, DateTimeKind.Utc);
        var server = new WorkRequestResultDto(
            id,
            WorkRequestStatus.Cancelling,
            "summary",
            new[]
            {
                new AgentRunDto(
                    runId,
                    "WR-1",
                    "claude",
                    "sonnet",
                    "T2",
                    AgentRunStatus.Completed,
                    started,
                    started.AddSeconds(5),
                    "{\"a\":1}",
                    null,
                    "Rule",
                    PromptTemplateId: "executor/run",
                    PromptTemplateVersion: 2
                ),
            },
            "Title",
            "https://x/y.git",
            "main",
            "analyze"
        );

        var json = JsonSerializer.Serialize(server, ServerJson);
        var client = JsonSerializer.Deserialize<WorkRequestDetail>(json, ClientJson)!;

        Assert.Equal(id, client.Id);
        Assert.Equal(WorkRequestState.Cancelling, client.Status);
        Assert.Equal("summary", client.Summary);
        Assert.Equal(
            ("Title", "https://x/y.git", "main", "analyze"),
            (client.Title, client.RepoUrl, client.Branch, client.Mode)
        );
        var run = Assert.Single(client.Runs);
        Assert.Equal(
            (runId, "WR-1", "claude", "sonnet", "T2", "Completed"),
            (run.Id, run.PackageId, run.Cli, run.Model, run.Tier, run.Status)
        );
        Assert.Equal(started, run.StartedUtc);
        Assert.Equal(started.AddSeconds(5), run.EndedUtc);
        Assert.Equal("{\"a\":1}", run.ResultJson);
        Assert.Equal("Rule", run.RoutingSource);
        Assert.Equal(("executor/run", 2), (run.PromptTemplateId, run.PromptTemplateVersion));
    }

    [Fact]
    public void ServerPage_DeserializesIntoClientPage()
    {
        var id = Guid.NewGuid();
        var page = new PagedResult<WorkRequestDto>(
            new[]
            {
                new WorkRequestDto(
                    id,
                    "T",
                    WorkRequestStatus.Failed,
                    "boom",
                    new DateTime(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc)
                ),
            },
            Total: 41,
            Skip: 20,
            Take: 20
        );

        var client = JsonSerializer.Deserialize<WorkRequestPage>(
            JsonSerializer.Serialize(page, ServerJson),
            ClientJson
        )!;

        Assert.Equal((41, 20, 20), (client.Total, client.Skip, client.Take));
        var item = Assert.Single(client.Items);
        Assert.Equal(
            (id, "T", WorkRequestState.Failed, "boom"),
            (item.Id, item.Title, item.Status, item.Summary)
        );
    }

    [Fact]
    public void ClientCreateBody_UsesTheFieldNamesTheApiBindsTo()
    {
        var json = JsonSerializer.Serialize(
            new CreateWorkRequestBody(
                "T",
                "D",
                "https://x/y.git",
                "main",
                "implement",
                DryRun: true
            ),
            ClientJson
        );

        using var doc = JsonDocument.Parse(json);
        var names = doc
            .RootElement.EnumerateObject()
            .Select(p => p.Name.ToLowerInvariant())
            .OrderBy(n => n)
            .ToList();
        // Các thuộc tính của CreateWorkRequestRequest trong WorkRequestsController (model binding không phân biệt hoa thường).
        var apiProperties = typeof(Hrm.Api.Controllers.CreateWorkRequestRequest)
            .GetProperties()
            .Select(p => p.Name.ToLowerInvariant())
            .OrderBy(n => n)
            .ToList();
        Assert.Equal(apiProperties, names);
    }

    [Fact]
    public void ModeAndRetryNames_MatchTheServerValues()
    {
        Assert.Equal(WorkRequestModes.Implement, WorkRequestModeNames.Implement);
        Assert.Equal(WorkRequestModes.Analyze, WorkRequestModeNames.Analyze);
        Assert.All(WorkRequestModeNames.All, mode => Assert.True(WorkRequestModes.IsValid(mode)));

        Assert.Equal(nameof(RetryMode.Requeue), RetryModeNames.Requeue);
        Assert.Equal(nameof(RetryMode.NewRequest), RetryModeNames.NewRequest);
    }

    [Fact]
    public void ClientStates_AreTerminalExactlyWhenTheDomainSaysSo()
    {
        foreach (var status in Enum.GetValues<WorkRequestStatus>())
        {
            var domainRequest = new WorkRequest(Guid.NewGuid(), "t", "d");
            // IsTerminal của domain phụ thuộc Status; dựng trạng thái tương ứng bằng các chuyển hợp lệ.
            switch (status)
            {
                case WorkRequestStatus.Running:
                    domainRequest.MarkRunning();
                    break;
                case WorkRequestStatus.Completed:
                    domainRequest.MarkRunning();
                    domainRequest.MarkCompleted("s");
                    break;
                case WorkRequestStatus.Failed:
                    domainRequest.MarkRunning();
                    domainRequest.MarkFailed("f");
                    break;
                case WorkRequestStatus.Cancelling:
                    domainRequest.MarkRunning();
                    domainRequest.RequestCancel();
                    break;
                case WorkRequestStatus.Cancelled:
                    domainRequest.RequestCancel();
                    break;
                case WorkRequestStatus.AwaitingApproval:
                    domainRequest.MarkRunning();
                    domainRequest.AwaitApproval();
                    break;
            }

            Assert.Equal(status, domainRequest.Status);
            Assert.Equal(domainRequest.IsTerminal, ((WorkRequestState)(int)status).IsTerminal());
        }
    }
}
