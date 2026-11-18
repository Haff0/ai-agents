using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPrReviewFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ReviewRoundId",
                table: "AgentRuns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunKind",
                table: "AgentRuns",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReviewRounds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    TriggerKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    HeadBranch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    HeadSha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BaseBranch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    FeedbackJson = table.Column<string>(type: "jsonb", nullable: false),
                    ClassificationJson = table.Column<string>(type: "jsonb", nullable: true),
                    Snapshot = table.Column<string>(type: "text", nullable: true),
                    SnapshotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CommitSha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    PublishAttempts = table.Column<int>(type: "integer", nullable: false),
                    ReviewRequested = table.Column<bool>(type: "boolean", nullable: false),
                    CancelRequested = table.Column<bool>(type: "boolean", nullable: false),
                    BudgetUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovalExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LeaseOwner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    LeaseExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewRounds", x => x.Id);
                    table.UniqueConstraint("AK_ReviewRounds_TenantId_WorkRequestId_Id", x => new { x.TenantId, x.WorkRequestId, x.Id });
                    table.CheckConstraint("CK_ReviewRounds_Index", "\"Index\" BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_ReviewRounds_WorkRequests_TenantId_WorkRequestId",
                        columns: x => new { x.TenantId, x.WorkRequestId },
                        principalTable: "WorkRequests",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReviewReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoundId = table.Column<Guid>(type: "uuid", nullable: true),
                    Key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ExternalId = table.Column<long>(type: "bigint", nullable: false),
                    ReplyTo = table.Column<long>(type: "bigint", nullable: true),
                    Actor = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Reply = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    Delivered = table.Column<bool>(type: "boolean", nullable: false),
                    DeliveryOwner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DeliveryLeaseUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReviewReceipts_ReviewRounds_TenantId_WorkRequestId_RoundId",
                        columns: x => new { x.TenantId, x.WorkRequestId, x.RoundId },
                        principalTable: "ReviewRounds",
                        principalColumns: new[] { "TenantId", "WorkRequestId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ReviewReceipts_WorkRequests_TenantId_WorkRequestId",
                        columns: x => new { x.TenantId, x.WorkRequestId },
                        principalTable: "WorkRequests",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_ReviewRoundId",
                table: "AgentRuns",
                column: "ReviewRoundId");

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_TenantId_WorkRequestId_ReviewRoundId",
                table: "AgentRuns",
                columns: new[] { "TenantId", "WorkRequestId", "ReviewRoundId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewReceipts_Delivered",
                table: "ReviewReceipts",
                column: "Delivered");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewReceipts_TenantId_WorkRequestId",
                table: "ReviewReceipts",
                columns: new[] { "TenantId", "WorkRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewReceipts_TenantId_WorkRequestId_RoundId",
                table: "ReviewReceipts",
                columns: new[] { "TenantId", "WorkRequestId", "RoundId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewReceipts_WorkRequestId_Key",
                table: "ReviewReceipts",
                columns: new[] { "WorkRequestId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReviewRounds_TenantId_WorkRequestId",
                table: "ReviewRounds",
                columns: new[] { "TenantId", "WorkRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReviewRounds_UpdatedUtc",
                table: "ReviewRounds",
                column: "UpdatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewRounds_WorkRequestId",
                table: "ReviewRounds",
                column: "WorkRequestId",
                unique: true,
                filter: "\"State\" <> 'Completed'");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewRounds_WorkRequestId_Index",
                table: "ReviewRounds",
                columns: new[] { "WorkRequestId", "Index" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AgentRuns_ReviewRounds_TenantId_WorkRequestId_ReviewRoundId",
                table: "AgentRuns",
                columns: new[] { "TenantId", "WorkRequestId", "ReviewRoundId" },
                principalTable: "ReviewRounds",
                principalColumns: new[] { "TenantId", "WorkRequestId", "Id" },
                onDelete: ReferentialAction.Cascade);
            migrationBuilder.Sql("""
                ALTER TABLE "ReviewRounds" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ReviewRounds" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "ReviewRounds"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
            migrationBuilder.Sql("""
                ALTER TABLE "ReviewReceipts" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "ReviewReceipts" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "ReviewReceipts"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AgentRuns_ReviewRounds_TenantId_WorkRequestId_ReviewRoundId",
                table: "AgentRuns");

            migrationBuilder.DropTable(
                name: "ReviewReceipts");

            migrationBuilder.DropTable(
                name: "ReviewRounds");

            migrationBuilder.DropIndex(
                name: "IX_AgentRuns_ReviewRoundId",
                table: "AgentRuns");

            migrationBuilder.DropIndex(
                name: "IX_AgentRuns_TenantId_WorkRequestId_ReviewRoundId",
                table: "AgentRuns");

            migrationBuilder.DropColumn(
                name: "ReviewRoundId",
                table: "AgentRuns");

            migrationBuilder.DropColumn(
                name: "RunKind",
                table: "AgentRuns");
        }
    }
}
