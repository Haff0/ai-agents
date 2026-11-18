using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRoutingDecisionLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RoutingDecisionLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    EscalationIndex = table.Column<int>(type: "integer", nullable: false),
                    Tier = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: false
                    ),
                    Source = table.Column<string>(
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
                    Reasons = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                    TriageComplexity = table.Column<int>(type: "integer", nullable: true),
                    TriageTier = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: true
                    ),
                    TriageRisk = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: true
                    ),
                    TriageConfidence = table.Column<double>(
                        type: "double precision",
                        nullable: true
                    ),
                    RoutingDurationMs = table.Column<long>(type: "bigint", nullable: false),
                    Outcome = table.Column<string>(
                        type: "character varying(32)",
                        maxLength: 32,
                        nullable: false
                    ),
                    FailureKind = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    RunDurationMs = table.Column<long>(type: "bigint", nullable: true),
                    CreatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CompletedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoutingDecisionLogs", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_RoutingDecisionLogs_AgentRunId",
                table: "RoutingDecisionLogs",
                column: "AgentRunId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_RoutingDecisionLogs_CreatedUtc",
                table: "RoutingDecisionLogs",
                column: "CreatedUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_RoutingDecisionLogs_WorkRequestId",
                table: "RoutingDecisionLogs",
                column: "WorkRequestId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "RoutingDecisionLogs");
        }
    }
}
