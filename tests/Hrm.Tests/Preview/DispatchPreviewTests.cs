using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Features.Dispatch;
using Hrm.Tests.Dispatch;
using Hrm.Tests.Workspace;
using Hrm.Worker.Dispatch;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Preview;

public sealed class DispatchPreviewTests
{
    [Fact]
    public async Task DryRunReturnsDagAndRoutingWithoutWorkspaceRunnerOrReport()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        using var files = new TempDir();
        File.WriteAllText(files.Sub("a.md"), Pkg.FrontMatter(id: "A", plan: "032"));
        File.WriteAllText(
            files.Sub("b.md"),
            Pkg.FrontMatter(id: "B", plan: "032", extra: "depends_on:\n  - A")
        );
        using var scope = rig.Scope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<PlanDispatcher>();
        var result = await dispatcher.RunAsync(
            new(
                "032",
                null,
                "main",
                files.Path,
                Approved: true,
                ReportDirectory: files.Sub("reports"),
                DryRun: true
            ),
            default
        );
        Assert.Equal(DispatchStatus.Previewed, result.Status);
        Assert.Equal(2, result.PreviewPackages!.Count);
        Assert.Equal(new[] { "A" }, result.PreviewPackages[1].DependsOn);
        Assert.Equal(0, rig.Bomb.Calls);
        Assert.False(Directory.Exists(files.Sub("reports")));
        Assert.Null(result.Report);
        using (var single = new TempDir())
        {
            File.WriteAllText(single.Sub("a.md"), Pkg.FrontMatter(id: "A", plan: "032"));
            var smaller = await dispatcher.RunAsync(
                new("032", null, "main", single.Path, DryRun: true),
                default
            );
            Assert.True(
                result.PreviewPackages.Sum(p => p.EstimatedCostMax)
                    > smaller.PreviewPackages!.Sum(p => p.EstimatedCostMax)
            );
        }
        var noLocal = await dispatcher.RunAsync(
            new("032", "https://example.com/repo.git", "main", DryRun: true),
            default
        );
        Assert.Equal(DispatchStatus.InvalidPlan, noLocal.Status);
        Assert.Equal(0, rig.Bomb.Calls);
    }

    [Fact]
    public async Task WorkerDryRunFlagHasSuccessExitAndRejectsExecutionFlags()
    {
        using var rig = new PreviewRig();
        await rig.Seed();
        using var files = new TempDir();
        File.WriteAllText(files.Sub("a.md"), Pkg.FrontMatter(plan: "032"));
        var (parsed, error) = DispatchArguments.Parse(
            new[] { "--plan", "032", "--packages", files.Path, "--dry-run" }
        );
        Assert.Null(error);
        var output = new StringWriter();
        Assert.Equal(0, await DispatchCommand.ExecuteAsync(parsed!, rig.Services, output, default));
        Assert.Contains("USD", output.ToString());
        Assert.Equal(0, rig.Bomb.Calls);
        Assert.NotNull(
            DispatchArguments
                .Parse(
                    new[] { "--plan", "032", "--packages", files.Path, "--dry-run", "--approve" }
                )
                .Error
        );
        Assert.NotNull(DispatchArguments.Parse(new[] { "--plan", "032", "--dry-run" }).Error);
    }
}
