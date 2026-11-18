using System;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Hrm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261013190000_AddApprovalRequests")]
public sealed class AddApprovalRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ApprovalRequests",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                Stage = table.Column<string>(
                    type: "character varying(16)",
                    maxLength: 16,
                    nullable: false
                ),
                Decision = table.Column<string>(
                    type: "character varying(16)",
                    maxLength: 16,
                    nullable: false
                ),
                Snapshot = table.Column<string>(type: "text", nullable: false),
                SnapshotHash = table.Column<string>(
                    type: "character varying(64)",
                    maxLength: 64,
                    nullable: false
                ),
                Reasons = table.Column<string>(
                    type: "character varying(2000)",
                    maxLength: 2000,
                    nullable: false
                ),
                CreatedUtc = table.Column<DateTime>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                ExpiresUtc = table.Column<DateTime>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
                DecidedUtc = table.Column<DateTime>(
                    type: "timestamp with time zone",
                    nullable: true
                ),
                DecidedBy = table.Column<string>(
                    type: "character varying(200)",
                    maxLength: 200,
                    nullable: true
                ),
                DecisionReason = table.Column<string>(
                    type: "character varying(1000)",
                    maxLength: 1000,
                    nullable: true
                ),
                Version = table.Column<Guid>(type: "uuid", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApprovalRequests", x => x.Id);
                table.ForeignKey(
                    "FK_ApprovalRequests_WorkRequests_WorkRequestId",
                    x => x.WorkRequestId,
                    "WorkRequests",
                    "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_ApprovalRequests_WorkRequestId_Stage_SnapshotHash",
            table: "ApprovalRequests",
            columns: new[] { "WorkRequestId", "Stage", "SnapshotHash" }
        );
        migrationBuilder.CreateIndex(
            name: "IX_ApprovalRequests_Decision_ExpiresUtc",
            table: "ApprovalRequests",
            columns: new[] { "Decision", "ExpiresUtc" }
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("ApprovalRequests");
}
