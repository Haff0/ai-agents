using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantsAndProjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_IdempotencyKey",
                table: "WorkRequests"
            );

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "WorkRequests",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-0000000000a1")
            );

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "WorkRequests",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000001")
            );

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "RoutingDecisionLogs",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000001")
            );

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "AgentRuns",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000001")
            );

            migrationBuilder.CreateTable(
                name: "Tenants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    CreatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tenants", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "Projects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    RepoUrl = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                    DefaultBranch = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: false
                    ),
                    SettingsJson = table.Column<string>(type: "jsonb", nullable: true),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    UpdatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Projects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Projects_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "ProjectMembers",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(
                        type: "character varying(32)",
                        maxLength: 32,
                        nullable: false
                    ),
                    AddedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectMembers", x => new { x.ProjectId, x.SubjectId });
                    table.ForeignKey(
                        name: "FK_ProjectMembers_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.InsertData(
                table: "Tenants",
                columns: new[] { "Id", "CreatedUtc", "Name" },
                values: new object[]
                {
                    new Guid("00000000-0000-0000-0000-000000000001"),
                    new DateTime(2026, 10, 10, 0, 0, 0, 0, DateTimeKind.Utc),
                    "Default",
                }
            );

            migrationBuilder.InsertData(
                table: "Projects",
                columns: new[]
                {
                    "Id",
                    "CreatedUtc",
                    "DefaultBranch",
                    "IsDefault",
                    "Name",
                    "RepoUrl",
                    "SettingsJson",
                    "TenantId",
                    "UpdatedUtc",
                },
                values: new object[]
                {
                    new Guid("00000000-0000-0000-0000-0000000000a1"),
                    new DateTime(2026, 10, 10, 0, 0, 0, 0, DateTimeKind.Utc),
                    "main",
                    true,
                    "Default",
                    null,
                    null,
                    new Guid("00000000-0000-0000-0000-000000000001"),
                    new DateTime(2026, 10, 10, 0, 0, 0, 0, DateTimeKind.Utc),
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_ProjectId_CreatedUtc",
                table: "WorkRequests",
                columns: new[] { "ProjectId", "CreatedUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_ProjectId_Status",
                table: "WorkRequests",
                columns: new[] { "ProjectId", "Status" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_TenantId_IdempotencyKey",
                table: "WorkRequests",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_RoutingDecisionLogs_TenantId",
                table: "RoutingDecisionLogs",
                column: "TenantId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_TenantId",
                table: "AgentRuns",
                column: "TenantId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMembers_TenantId_SubjectId",
                table: "ProjectMembers",
                columns: new[] { "TenantId", "SubjectId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TenantId_Default",
                table: "Projects",
                column: "TenantId",
                unique: true,
                filter: "\"IsDefault\" = TRUE"
            );

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TenantId_Name",
                table: "Projects",
                columns: new[] { "TenantId", "Name" },
                unique: true
            );

            migrationBuilder.AddForeignKey(
                name: "FK_WorkRequests_Projects_ProjectId",
                table: "WorkRequests",
                column: "ProjectId",
                principalTable: "Projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WorkRequests_Projects_ProjectId",
                table: "WorkRequests"
            );

            migrationBuilder.DropTable(name: "ProjectMembers");

            migrationBuilder.DropTable(name: "Projects");

            migrationBuilder.DropTable(name: "Tenants");

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_ProjectId_CreatedUtc",
                table: "WorkRequests"
            );

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_ProjectId_Status",
                table: "WorkRequests"
            );

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_TenantId_IdempotencyKey",
                table: "WorkRequests"
            );

            migrationBuilder.DropIndex(
                name: "IX_RoutingDecisionLogs_TenantId",
                table: "RoutingDecisionLogs"
            );

            migrationBuilder.DropIndex(name: "IX_AgentRuns_TenantId", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "ProjectId", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "TenantId", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "TenantId", table: "RoutingDecisionLogs");

            migrationBuilder.DropColumn(name: "TenantId", table: "AgentRuns");

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_IdempotencyKey",
                table: "WorkRequests",
                column: "IdempotencyKey",
                unique: true
            );
        }
    }
}
