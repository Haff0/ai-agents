using Hrm.Application;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Dispatch;
using Hrm.Infrastructure;
using Hrm.Infrastructure.Dispatch;
using Hrm.Infrastructure.Observability;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Hrm.Worker.Dispatch;

/// <summary>
/// <c>hrm-worker dispatch</c> (plan 003): một lệnh chạy một lần cho Engineering Director. Không nhận job từ RabbitMQ và không
/// ghi DB: đọc package của một plan, kiểm DAG, (khi có <c>--approve</c>) chạy song song qua sandbox, hợp nhất vào
/// <c>integration/&lt;plan&gt;</c>, build/test và ghi <c>director/reports/&lt;plan&gt;.md</c>.
/// </summary>
public static class DispatchCommand
{
    public const string Name = "dispatch";

    public static class ExitCodes
    {
        public const int Green = 0;
        public const int Incomplete = 1;
        public const int InvalidPlan = 2;
        public const int AwaitingApproval = 3;
        public const int EnvironmentNotReady = 4;
        public const int Cancelled = 130;
    }

    public static bool IsRequested(string[] args) =>
        args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Điểm vào từ <c>Program.cs</c>: dựng host tối giản (không consumer/hosted service) rồi chạy lệnh.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var (parsed, error) = DispatchArguments.Parse(args.Skip(1).ToArray());
        if (parsed is null)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(DispatchArguments.Usage);
            return ExitCodes.InvalidPlan;
        }

        // Không truyền args cho builder: --plan/--repo không phải khoá cấu hình.
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddHrmObservability(builder.Configuration, "Hrm.Dispatch");
        builder.Services.AddSingleton<ISandboxEnvironment>(
            new SandboxEnvironment(builder.Environment.EnvironmentName)
        );
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddApplication();
        builder.Services.AddDispatch(builder.Configuration);

        using var host = builder.Build();
        // Initialize exporters without starting the Worker/Outbox hosted services in this one-shot command.
        host.Services.GetRequiredService<MeterProvider>();
        host.Services.GetRequiredService<TracerProvider>();
        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true; // huỷ hàng loạt có kiểm soát thay vì giết tiến trình giữa chừng
            cts.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            return await ExecuteAsync(parsed, host.Services, Console.Out, cts.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>Phần lõi, tách khỏi việc dựng host để test được với các phụ thuộc giả.</summary>
    public static async Task<int> ExecuteAsync(
        DispatchArguments args,
        IServiceProvider services,
        TextWriter output,
        CancellationToken ct
    )
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var options = sp.GetRequiredService<IOptions<DispatchOptions>>().Value;

        if (await RejectBeforeRunAsync(args, sp, output, ct) is { } rejected)
            return rejected;

        var request = new DispatchRequest(
            args.PlanId,
            args.RepoUrl,
            args.BaseBranch,
            args.PackagesDirectory,
            args.Approve,
            args.ReportDirectory ?? options.ReportDir,
            MaxParallel: args.MaxParallel,
            MaxRuns: args.MaxRuns,
            DryRun: args.DryRun
        );

        DispatchResult result;
        try
        {
            result = await sp.GetRequiredService<PlanDispatcher>()
                .RunAsync(request, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            output.WriteLine("Đã huỷ.");
            return ExitCodes.Cancelled;
        }

        Print(result, output);
        if (
            args.Publish
            && await PublishAsync(new PublishJob(args, result), sp, output, ct) is { } failed
        )
            return failed;
        return result.Status switch
        {
            DispatchStatus.Completed or DispatchStatus.Previewed => ExitCodes.Green,
            DispatchStatus.Incomplete or DispatchStatus.VerificationFailed => ExitCodes.Incomplete,
            DispatchStatus.AwaitingApproval => ExitCodes.AwaitingApproval,
            DispatchStatus.Cancelled => ExitCodes.Cancelled,
            _ => ExitCodes.InvalidPlan,
        };
    }

    /// <summary>Tham số lệnh và kết quả điều phối dùng cho bước publish.</summary>
    private sealed record PublishJob(DispatchArguments Args, DispatchResult Result);

    /// <summary>Từ chối trước khi chạy: dry-run không được kèm approve/publish; approve cần môi trường sẵn sàng.</summary>
    private static async Task<int?> RejectBeforeRunAsync(
        DispatchArguments args,
        IServiceProvider sp,
        TextWriter output,
        CancellationToken ct
    )
    {
        if (args.DryRun && (args.Publish || args.Approve))
        {
            output.WriteLine("Dry-run cannot approve or publish.");
            return ExitCodes.InvalidPlan;
        }
        if (!args.Approve)
            return null;
        var problem = await CheckEnvironmentAsync(sp, ct).ConfigureAwait(false);
        if (problem is null)
            return null;
        output.WriteLine("Môi trường chưa sẵn sàng, không chạy AI nào: " + problem);
        return ExitCodes.EnvironmentNotReady;
    }

    /// <summary>Đẩy nhánh tích hợp và tạo/dùng lại draft PR; trả mã thoát nếu không publish được, null nếu thành công.</summary>
    private static async Task<int?> PublishAsync(
        PublishJob job,
        IServiceProvider sp,
        TextWriter output,
        CancellationToken ct
    )
    {
        var (args, result) = (job.Args, job.Result);
        if (
            result.Status != DispatchStatus.Completed
            || result.Report is not { Green: true } report
            || string.IsNullOrWhiteSpace(result.IntegrationRepoPath)
            || string.IsNullOrWhiteSpace(args.RepoUrl)
        )
        {
            output.WriteLine("Không publish: cần mọi package Accepted và build/test thành công.");
            return ExitCodes.Incomplete;
        }

        try
        {
            var requestToPublish = new GitPublishRequest(
                args.RepoUrl,
                result.IntegrationRepoPath,
                report.IntegrationBranch!,
                args.BaseBranch,
                $"feat(plan-{report.PlanId}): AI integration",
                PrDescriptionBuilder.Build(report)
            );
            var pull = await sp.GetRequiredService<IGitHost>()
                .PublishAsync(requestToPublish, ct)
                .ConfigureAwait(false);

            if (args.WorkRequestId is { } workRequestId)
                output.WriteLine(await RecordPullRequestAsync(sp, workRequestId, pull, ct));

            output.WriteLine($"Draft/reused PR #{pull.Number}: {pull.Url}");
            return null;
        }
        catch (OperationCanceledException)
        {
            return ExitCodes.Cancelled;
        }
        catch (Exception ex)
            when (ex
                    is ArgumentException
                        or InvalidOperationException
                        or HttpRequestException
                        or Hrm.Application.Abstractions.Workspace.WorkspaceException
            )
        {
            // Never echo Git stderr, request contents, API payload or credentials.
            output.WriteLine(
                "Không publish được nhánh tích hợp. Kiểm tra GitHost credentials, remote và quyền repository."
            );
            return ExitCodes.Incomplete;
        }
    }

    /// <summary>Gắn PR vào WorkRequest nếu tìm thấy; trả dòng thông báo kết quả để in.</summary>
    private static async Task<string> RecordPullRequestAsync(
        IServiceProvider sp,
        Guid workRequestId,
        PullRequestInfo pull,
        CancellationToken ct
    )
    {
        var repo = sp.GetRequiredService<IWorkRepository>();
        var workRequest = await repo.GetAsync(workRequestId, ct).ConfigureAwait(false);
        if (workRequest is null)
        {
            return $"Bỏ qua cập nhật PR cho WorkRequest {workRequestId}: không tìm thấy bản ghi.";
        }
        workRequest.SetPullRequest(pull.Url, pull.Number, pull.State ?? "open");
        await repo.UpdateAsync(workRequest, ct).ConfigureAwait(false);
        return $"Đã cập nhật WorkRequest {workRequestId} với PR #{pull.Number}: {pull.Url}";
    }

    /// <summary>Preflight giống Worker: có AI CLI dùng được, sandbox hợp lệ (production không NoSandbox), workspace ghi được.</summary>
    private static async Task<string?> CheckEnvironmentAsync(
        IServiceProvider sp,
        CancellationToken ct
    )
    {
        var guard = sp.GetService<SandboxStartupGuard>();
        if (guard is not null)
        {
            try
            {
                await guard.EnsureAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException)
            {
                return ex.Message;
            }
        }

        var preflight = sp.GetService<CliPreflight>();
        var registry = sp.GetService<CliAvailabilityRegistry>();
        if (preflight is not null && registry is not null)
        {
            registry.Report(await preflight.ProbeAllAsync(ct).ConfigureAwait(false));
            if (!registry.AnyAvailable)
                return "không có AI CLI nào khả dụng (cài CLI hoặc sửa AiCli:Providers:<cli>:Executable).";
        }

        var workspace = sp.GetService<IOptions<WorkspaceOptions>>();
        if (workspace is not null)
        {
            var (ok, error) = WorkspaceRootProbe.Verify(workspace.Value.RootPath);
            if (!ok)
                return error;
        }

        return null;
    }

    private static void Print(DispatchResult result, TextWriter output)
    {
        foreach (var issue in result.Issues)
            output.WriteLine((issue.IsError ? "LỖI " : "CẢNH BÁO ") + issue);

        if (result.Graph is { Packages.Count: > 0 } graph && result.Report is null)
            PrintGraph(graph, output);

        if (result.PreviewPackages is { } estimates)
            PrintPreview(estimates, result.PreviewWarnings, output);
        switch (result.Status)
        {
            case DispatchStatus.InvalidPlan:
                output.WriteLine("Plan không hợp lệ: sửa các lỗi trên rồi chạy lại.");
                break;
            case DispatchStatus.AwaitingApproval:
                output.WriteLine(
                    "DAG hợp lệ. Người duyệt DAG và chồng lấn files_scope rồi chạy lại với --approve để bắt đầu."
                );
                break;
        }

        if (result.Report is { } report)
            PrintReport(report, result.ReportPath, output);
    }

    private static void PrintGraph(PackageGraph graph, TextWriter output)
    {
        output.WriteLine($"DAG ({graph.Packages.Count} package):");
        var levels = graph.Levels();
        for (var i = 0; i < levels.Count; i++)
        {
            foreach (var p in levels[i])
            {
                var deps =
                    p.DependsOn.Count == 0 ? string.Empty : $" <- {string.Join(", ", p.DependsOn)}";
                output.WriteLine(
                    $"  [{i}] {p.Id} ({p.Role}, {p.Tier ?? "định tuyến"}): {p.Title}{deps}"
                );
            }
        }
    }

    private static void PrintPreview(
        IReadOnlyList<Hrm.Contracts.WorkRequests.PreviewPackage> estimates,
        IReadOnlyList<string>? warnings,
        TextWriter output
    )
    {
        foreach (var package in estimates)
            output.WriteLine(
                $"{package.Id}: {package.Routing?.Cli}/{package.Routing?.Model} {package.EstimatedCostMin:0.######}..{package.EstimatedCostMax:0.######} USD; {package.EstimatedMinutesMin}..{package.EstimatedMinutesMax} min"
            );
        output.WriteLine(
            "Estimates only; no workspace, execution or spending reservation was created."
        );
        foreach (var warning in warnings ?? Array.Empty<string>())
            output.WriteLine("Warning: " + warning);
    }

    private static void PrintReport(DispatchReport report, string? reportPath, TextWriter output)
    {
        output.WriteLine(
            $"Plan {report.PlanId}: {report.Accepted}/{report.Packages.Count} package Accepted, "
                + $"{report.TotalEscalations} lần leo thang, build/test: {BuildLabel(report.BuildPassed)}."
        );
        foreach (var p in report.Packages)
            output.WriteLine(
                $"  {p.Id}: {p.Status} ({p.Tier ?? "-"}, {p.Runs} run, merge: {p.Merge})"
                    + (p.Reason is null ? string.Empty : $" - {p.Reason}")
            );
        if (reportPath is not null)
            output.WriteLine($"Báo cáo: {reportPath}");
    }

    private static string BuildLabel(bool? passed) =>
        passed is null ? "chưa chạy"
        : passed.Value ? "đạt"
        : "không đạt";
}
