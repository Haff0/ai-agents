using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiRepoRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IntegrationCommandsJson",
                table: "WorkRequests",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReposJson",
                table: "WorkRequests",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RepoAlias",
                table: "AgentRuns",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WorkRequestRepos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Alias = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RepoUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    BaseBranch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DependsOnJson = table.Column<string>(type: "jsonb", nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ValidationCommandsJson = table.Column<string>(type: "jsonb", nullable: true),
                    BaseCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Snapshot = table.Column<string>(type: "text", nullable: true),
                    Context = table.Column<string>(type: "character varying(12000)", maxLength: 12000, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CommitSha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PullRequestUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    PullRequestNumber = table.Column<int>(type: "integer", nullable: true),
                    PullRequestState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkRequestRepos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkRequestRepos_WorkRequests_TenantId_WorkRequestId",
                        columns: x => new { x.TenantId, x.WorkRequestId },
                        principalTable: "WorkRequests",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequestRepos_TenantId_WorkRequestId",
                table: "WorkRequestRepos",
                columns: new[] { "TenantId", "WorkRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequestRepos_WorkRequestId_Alias",
                table: "WorkRequestRepos",
                columns: new[] { "WorkRequestId", "Alias" },
                unique: true);
            migrationBuilder.Sql("""
                ALTER TABLE "WorkRequestRepos" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "WorkRequestRepos" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "WorkRequestRepos"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkRequestRepos");

            migrationBuilder.DropColumn(
                name: "IntegrationCommandsJson",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "ReposJson",
                table: "WorkRequests");

            migrationBuilder.DropColumn(
                name: "RepoAlias",
                table: "AgentRuns");
        }
    }
}
