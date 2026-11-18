using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCandidateRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CandidateRunId",
                table: "AgentRuns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_WorkRequests_TenantId_Id",
                table: "WorkRequests",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateTable(
                name: "CandidateRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    PackageId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    Cli = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Model = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Verdict = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ScoreJson = table.Column<string>(type: "jsonb", nullable: true),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CandidateRuns", x => x.Id);
                    table.CheckConstraint("CK_CandidateRuns_Index", "\"Index\" BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_CandidateRuns_WorkRequests_TenantId_WorkRequestId",
                        columns: x => new { x.TenantId, x.WorkRequestId },
                        principalTable: "WorkRequests",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_CandidateRunId",
                table: "AgentRuns",
                column: "CandidateRunId");

            migrationBuilder.CreateIndex(
                name: "IX_CandidateRuns_GroupId_Index",
                table: "CandidateRuns",
                columns: new[] { "GroupId", "Index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CandidateRuns_TenantId_WorkRequestId",
                table: "CandidateRuns",
                columns: new[] { "TenantId", "WorkRequestId" });
            migrationBuilder.Sql("""
                ALTER TABLE "CandidateRuns" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "CandidateRuns" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "CandidateRuns"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CandidateRuns");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_WorkRequests_TenantId_Id",
                table: "WorkRequests");

            migrationBuilder.DropIndex(
                name: "IX_AgentRuns_CandidateRunId",
                table: "AgentRuns");

            migrationBuilder.DropColumn(
                name: "CandidateRunId",
                table: "AgentRuns");
        }
    }
}
