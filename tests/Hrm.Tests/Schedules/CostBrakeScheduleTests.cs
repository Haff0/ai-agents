using Hrm.Application.Abstractions.Cost;
using Hrm.Domain.Cost;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Schedules;

/// <summary>Phanh chi phí chỉ tạm dừng lần kích hoạt theo lịch (cron); không huỷ và không chặn chạy tay.</summary>
public sealed class CostBrakeScheduleTests
{
    private static readonly Dictionary<string, string?> Enforce = new()
    {
        ["Cost:Brake:Enabled"] = "true",
        ["Cost:Brake:Mode"] = "Enforce",
    };

    [Fact]
    public async Task Tripped_schedule_brake_skips_cron_firing_and_release_lets_the_next_one_run()
    {
        using var rig = new ScheduleRig(Enforce);
        await rig.Seed();
        var schedule = await rig.Create();
        var brake = await TripAsync(rig, CostBrakeModes.Enforce);

        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await rig.Worker().RunOnceAsync(default);

        using (var scope = rig.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var skipped = Assert.Single(await db.ScheduleRuns.ToListAsync());
            Assert.Equal("Skipped", skipped.Outcome);
            Assert.Equal("CostBrake", skipped.Reason);
            Assert.Null(skipped.WorkRequestId);
            Assert.Empty(await db.WorkRequests.ToListAsync());
        }
        await ReleaseAsync(rig, brake);
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await rig.Worker().RunOnceAsync(default);
        using var after = rig.Scope();
        var runs = await after
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .ScheduleRuns.OrderBy(r => r.CreatedUtc)
            .ToListAsync();
        Assert.Equal(2, runs.Count);
        Assert.NotNull(runs[1].WorkRequestId);
        Assert.Equal(schedule.Id, runs[1].ScheduleId);
    }

    [Fact]
    public async Task Dry_run_brake_does_not_stop_the_schedule()
    {
        using var rig = new ScheduleRig(Enforce);
        await rig.Seed();
        await rig.Create();
        await TripAsync(rig, CostBrakeModes.DryRun);

        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await rig.Worker().RunOnceAsync(default);

        using var scope = rig.Scope();
        var run = Assert.Single(
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .ScheduleRuns.ToListAsync()
        );
        Assert.NotNull(run.WorkRequestId);
    }

    [Fact]
    public async Task Manual_run_now_is_not_braked_because_a_person_asked_for_it()
    {
        using var rig = new ScheduleRig(Enforce);
        await rig.Seed();
        var schedule = await rig.Create();
        await TripAsync(rig, CostBrakeModes.Enforce);

        var run = await rig.Fire(schedule.Id, "manual-while-braked");

        Assert.NotNull(run.WorkRequestId);
    }

    [Fact]
    public async Task Brake_is_inert_when_disabled_even_if_a_tripped_row_exists()
    {
        using var rig = new ScheduleRig();
        await rig.Seed();
        await rig.Create();
        await TripAsync(rig, CostBrakeModes.Enforce);

        rig.Time.Advance(TimeSpan.FromMinutes(1));
        await rig.Worker().RunOnceAsync(default);

        using var scope = rig.Scope();
        var run = Assert.Single(
            await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .ScheduleRuns.ToListAsync()
        );
        Assert.NotNull(run.WorkRequestId);
    }

    private static async Task<Guid> TripAsync(ScheduleRig rig, string mode)
    {
        using var scope = rig.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var brake = CostBrake.Trip(
            new(
                rig.TenantId,
                rig.ProjectId,
                RunTriggerSources.Schedule,
                mode,
                "anomaly:source_spend",
                null
            ),
            rig.Time.GetUtcNow().UtcDateTime
        );
        db.CostBrakes.Add(brake);
        await db.SaveChangesAsync();
        return brake.Id;
    }

    private static async Task ReleaseAsync(ScheduleRig rig, Guid brake)
    {
        using var scope = rig.Scope();
        var released = await scope
            .ServiceProvider.GetRequiredService<ICostBrakeService>()
            .ReleaseAsync(rig.ProjectId, brake, "owner", "reviewed the spend", default);
        Assert.Equal(CostBrakeStates.Released, released!.State);
    }
}
