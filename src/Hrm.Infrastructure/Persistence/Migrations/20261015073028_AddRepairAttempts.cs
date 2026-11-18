using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRepairAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RepairSummaryJson",
                table: "AgentRuns",
                type: "jsonb",
                nullable: true
            );

            migrationBuilder.AddUniqueConstraint(
                name: "AK_AgentRuns_TenantId_Id",
                table: "AgentRuns",
                columns: new[] { "TenantId", "Id" }
            );

            migrationBuilder.CreateTable(
                name: "RepairAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvocationRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    FailureSignature = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Summary = table.Column<string>(
                        type: "character varying(16000)",
                        maxLength: 16000,
                        nullable: true
                    ),
                    Outcome = table.Column<string>(
                        type: "character varying(32)",
                        maxLength: 32,
                        nullable: false
                    ),
                    Cli = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Model = table.Column<string>(
                        type: "character varying(128)",
                        maxLength: 128,
                        nullable: false
                    ),
                    Tier = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Tokens = table.Column<long>(type: "bigint", nullable: true),
                    CostUsd = table.Column<decimal>(
                        type: "numeric(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: true
                    ),
                    StartedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    EndedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RepairAttempts", x => x.Id);
                    table.CheckConstraint("CK_RepairAttempts_Index", "\"Index\" BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_RepairAttempts_AgentRuns_TenantId_ParentRunId",
                        columns: x => new { x.TenantId, x.ParentRunId },
                        principalTable: "AgentRuns",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_RepairAttempts_ParentRunId_Index",
                table: "RepairAttempts",
                columns: new[] { "ParentRunId", "Index" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_RepairAttempts_TenantId_ParentRunId",
                table: "RepairAttempts",
                columns: new[] { "TenantId", "ParentRunId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_RepairAttempts_TenantId_WorkRequestId",
                table: "RepairAttempts",
                columns: new[] { "TenantId", "WorkRequestId" }
            );
            // Preserve RLS posture for an existing isolated deployment; startup application is optional.
            migrationBuilder.Sql(
                """
                DO $$ BEGIN
                  IF (SELECT relrowsecurity FROM pg_class WHERE oid = '"AgentRuns"'::regclass) THEN
                    ALTER TABLE "RepairAttempts" ENABLE ROW LEVEL SECURITY;
                    CREATE POLICY hrm_tenant_isolation ON "RepairAttempts"
                    USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                    WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                    IF (SELECT relforcerowsecurity FROM pg_class WHERE oid = '"AgentRuns"'::regclass) THEN
                      ALTER TABLE "RepairAttempts" FORCE ROW LEVEL SECURITY;
                    END IF;
                  END IF;
                END $$;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "RepairAttempts");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_AgentRuns_TenantId_Id",
                table: "AgentRuns"
            );

            migrationBuilder.DropColumn(name: "RepairSummaryJson", table: "AgentRuns");
        }
    }
}
