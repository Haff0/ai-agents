using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMaintenanceSchedules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ScheduleBudgetMonthUtc",
                table: "WorkRequests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ScheduleBudgetPerMonth",
                table: "WorkRequests",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ScheduleBudgetPerRun",
                table: "WorkRequests",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduleId",
                table: "WorkRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduleRunId",
                table: "WorkRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Schedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CronExpression = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestTemplate = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                    RepoUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Branch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    ConcurrencyLimit = table.Column<int>(type: "integer", nullable: false),
                    MaxBudgetPerRun = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    MaxBudgetPerMonth = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                    LastRunUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextRunUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DeletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Schedules", x => x.Id);
                    table.UniqueConstraint("AK_Schedules_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_Schedules_Limits", "\"MaxBudgetPerRun\" > 0 AND \"MaxBudgetPerMonth\" >= \"MaxBudgetPerRun\" AND \"ConcurrencyLimit\" = 1");
                    table.ForeignKey(
                        name: "FK_Schedules_Projects_TenantId_ProjectId",
                        columns: x => new { x.TenantId, x.ProjectId },
                        principalTable: "Projects",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduleId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    TriggerKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    FiredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    BudgetMonthUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    BudgetCommittedUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    FinishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScheduleRuns_Schedules_TenantId_ScheduleId",
                        columns: x => new { x.TenantId, x.ScheduleId },
                        principalTable: "Schedules",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_ScheduleId",
                table: "WorkRequests",
                column: "ScheduleId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleRuns_ScheduleId_BudgetMonthUtc",
                table: "ScheduleRuns",
                columns: new[] { "ScheduleId", "BudgetMonthUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleRuns_ScheduleId_CreatedUtc",
                table: "ScheduleRuns",
                columns: new[] { "ScheduleId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleRuns_ScheduleId_TriggerKey",
                table: "ScheduleRuns",
                columns: new[] { "ScheduleId", "TriggerKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleRuns_TenantId_ScheduleId",
                table: "ScheduleRuns",
                columns: new[] { "TenantId", "ScheduleId" });

            migrationBuilder.CreateIndex(
                name: "IX_Schedules_Enabled_NextRunUtc",
                table: "Schedules",
                columns: new[] { "Enabled", "NextRunUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Schedules_TenantId_ProjectId",
                table: "Schedules",
                columns: new[] { "TenantId", "ProjectId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ScheduleRuns");

            migrationBuilder.DropTable(
                name: "Schedules");

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_ScheduleId",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ScheduleBudgetMonthUtc",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ScheduleBudgetPerMonth",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ScheduleBudgetPerRun",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ScheduleId",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ScheduleRunId",
                table: "WorkRequests");
        }
    }
}
