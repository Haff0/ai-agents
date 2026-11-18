using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCostTrackingAndBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CostNote",
                table: "AgentRuns",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true
            );

            migrationBuilder.AddColumn<decimal>(
                name: "CostUsd",
                table: "AgentRuns",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true
            );

            migrationBuilder.AddColumn<long>(
                name: "InputTokens",
                table: "AgentRuns",
                type: "bigint",
                nullable: true
            );

            migrationBuilder.AddColumn<long>(
                name: "OutputTokens",
                table: "AgentRuns",
                type: "bigint",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PlanId",
                table: "AgentRuns",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "UsageSource",
                table: "AgentRuns",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "Budgets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(
                        type: "uuid",
                        nullable: false,
                        defaultValue: new Guid("00000000-0000-0000-0000-000000000001")
                    ),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: false
                    ),
                    ScopeKey = table.Column<string>(
                        type: "character varying(128)",
                        maxLength: 128,
                        nullable: false
                    ),
                    PeriodStartUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    PeriodEndUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    LimitUsd = table.Column<decimal>(
                        type: "numeric(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: true
                    ),
                    LimitRuns = table.Column<int>(type: "integer", nullable: true),
                    SpentUsd = table.Column<decimal>(
                        type: "numeric(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: false
                    ),
                    ReservedUsd = table.Column<decimal>(
                        type: "numeric(18,6)",
                        precision: 18,
                        scale: 6,
                        nullable: false
                    ),
                    Runs = table.Column<int>(type: "integer", nullable: false),
                    ReservedUntilUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    ApprovedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    ApprovedBy = table.Column<string>(
                        type: "character varying(128)",
                        maxLength: 128,
                        nullable: true
                    ),
                    ApprovalReason = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_Budgets", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_PlanId",
                table: "AgentRuns",
                column: "PlanId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_StartedUtc",
                table: "AgentRuns",
                column: "StartedUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_Budgets_TenantId_ProjectId_Scope_ScopeKey",
                table: "Budgets",
                columns: new[] { "TenantId", "ProjectId", "Scope", "ScopeKey" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "Budgets");

            migrationBuilder.DropIndex(name: "IX_AgentRuns_PlanId", table: "AgentRuns");

            migrationBuilder.DropIndex(name: "IX_AgentRuns_StartedUtc", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "CostNote", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "CostUsd", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "InputTokens", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "OutputTokens", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "PlanId", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "UsageSource", table: "AgentRuns");
        }
    }
}
