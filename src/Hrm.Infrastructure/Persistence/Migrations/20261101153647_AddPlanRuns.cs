using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlanRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlanRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    AnchorWorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SourceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceRef = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    BaseBranch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    State = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    DagVersion = table.Column<int>(type: "integer", nullable: false),
                    ApprovedSnapshotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BudgetUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    MaxRuns = table.Column<int>(type: "integer", nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    PauseReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PullRequestUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReplanCount = table.Column<int>(type: "integer", nullable: false),
                    LeaseOwner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LeaseExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PackageRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    PackageId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Tier = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    Cli = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    BranchName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AgentRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: true),
                    ReviewOutcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Merged = table.Column<bool>(type: "boolean", nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FinishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PackageRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PackageRuns_PlanRuns_PlanRunId",
                        column: x => x.PlanRunId,
                        principalTable: "PlanRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PlanRunDags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    PackagesJson = table.Column<string>(type: "jsonb", nullable: false),
                    IssuesJson = table.Column<string>(type: "jsonb", nullable: false),
                    EstimateJson = table.Column<string>(type: "jsonb", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanRunDags", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlanRunDags_PlanRuns_PlanRunId",
                        column: x => x.PlanRunId,
                        principalTable: "PlanRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PlanRunEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    PackageId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DataJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanRunEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlanRunEvents_PlanRuns_PlanRunId",
                        column: x => x.PlanRunId,
                        principalTable: "PlanRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PackageRuns_PlanRunId_PackageId",
                table: "PackageRuns",
                columns: new[] { "PlanRunId", "PackageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlanRunDags_PlanRunId_Version",
                table: "PlanRunDags",
                columns: new[] { "PlanRunId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlanRunEvents_PlanRunId_Sequence",
                table: "PlanRunEvents",
                columns: new[] { "PlanRunId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlanRuns_TenantId_AnchorWorkRequestId",
                table: "PlanRuns",
                columns: new[] { "TenantId", "AnchorWorkRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlanRuns_TenantId_ProjectId_PlanId",
                table: "PlanRuns",
                columns: new[] { "TenantId", "ProjectId", "PlanId" },
                unique: true,
                filter: "\"State\" NOT IN ('Completed','Failed','Cancelled')");

            migrationBuilder.CreateIndex(
                name: "IX_PlanRuns_TenantId_ProjectId_State",
                table: "PlanRuns",
                columns: new[] { "TenantId", "ProjectId", "State" });

            migrationBuilder.Sql("""
                ALTER TABLE "PlanRuns" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "PlanRuns" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "PlanRuns"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "PlanRunDags" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "PlanRunDags" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "PlanRunDags"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "PackageRuns" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "PackageRuns" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "PackageRuns"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "PlanRunEvents" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "PlanRunEvents" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "PlanRunEvents"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PackageRuns");

            migrationBuilder.DropTable(
                name: "PlanRunDags");

            migrationBuilder.DropTable(
                name: "PlanRunEvents");

            migrationBuilder.DropTable(
                name: "PlanRuns");
        }
    }
}
