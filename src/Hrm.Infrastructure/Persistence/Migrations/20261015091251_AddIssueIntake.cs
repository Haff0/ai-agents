using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIssueIntake : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalConnection",
                table: "WorkRequests",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalKey",
                table: "WorkRequests",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalSystem",
                table: "WorkRequests",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExternalUrl",
                table: "WorkRequests",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "IssueReportSequence",
                table: "WorkRequests",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "LastIssueStateHash",
                table: "WorkRequests",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExternalIssueReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalIssueReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalIssueReceipts_WorkRequests_WorkRequestId",
                        column: x => x.WorkRequestId,
                        principalTable: "WorkRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "IssueQueueJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    System = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Connection = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DedupeKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClaimedUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IssueQueueJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IssueQueueJobs_WorkRequests_WorkRequestId",
                        column: x => x.WorkRequestId,
                        principalTable: "WorkRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_ExternalSystem_ExternalKey",
                table: "WorkRequests",
                columns: new[] { "ExternalSystem", "ExternalKey" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkRequests_ExternalRef",
                table: "WorkRequests",
                sql: "(\"ExternalSystem\" IS NULL AND \"ExternalKey\" IS NULL AND \"ExternalUrl\" IS NULL AND \"ExternalConnection\" IS NULL) OR (\"ExternalSystem\" IS NOT NULL AND \"ExternalSystem\" IN ('github','jira') AND \"ExternalKey\" IS NOT NULL AND \"ExternalUrl\" IS NOT NULL AND \"ExternalConnection\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalIssueReceipts_SourceHash",
                table: "ExternalIssueReceipts",
                column: "SourceHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalIssueReceipts_TenantId",
                table: "ExternalIssueReceipts",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalIssueReceipts_WorkRequestId",
                table: "ExternalIssueReceipts",
                column: "WorkRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_IssueQueueJobs_Kind_System_Connection_DedupeKey",
                table: "IssueQueueJobs",
                columns: new[] { "Kind", "System", "Connection", "DedupeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IssueQueueJobs_Status_NextAttemptUtc",
                table: "IssueQueueJobs",
                columns: new[] { "Status", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IssueQueueJobs_TenantId",
                table: "IssueQueueJobs",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_IssueQueueJobs_WorkRequestId_Sequence",
                table: "IssueQueueJobs",
                columns: new[] { "WorkRequestId", "Sequence" });
            migrationBuilder.Sql("""
                DO $$ DECLARE t text; BEGIN
                  IF (SELECT relrowsecurity FROM pg_class WHERE oid = '"WorkRequests"'::regclass) THEN
                    FOREACH t IN ARRAY ARRAY['IssueQueueJobs', 'ExternalIssueReceipts'] LOOP
                      EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', t);
                      EXECUTE format($policy$CREATE POLICY hrm_tenant_isolation ON %I USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid) WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$policy$, t);
                      IF (SELECT relforcerowsecurity FROM pg_class WHERE oid = '"WorkRequests"'::regclass) THEN
                        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', t);
                      END IF;
                    END LOOP;
                  END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExternalIssueReceipts");

            migrationBuilder.DropTable(
                name: "IssueQueueJobs");

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_ExternalSystem_ExternalKey",
                table: "WorkRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkRequests_ExternalRef",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ExternalConnection",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ExternalKey",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ExternalSystem",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ExternalUrl",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "IssueReportSequence",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "LastIssueStateHash",
                table: "WorkRequests");
        }
    }
}
