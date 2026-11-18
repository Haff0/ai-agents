using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRetentionPurgedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PurgedAt",
                table: "WorkRequests",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "PurgedAt",
                table: "AgentRuns",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_PurgedAt",
                table: "WorkRequests",
                column: "PurgedAt",
                filter: "\"PurgedAt\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_UpdatedUtc_Unpurged",
                table: "WorkRequests",
                column: "UpdatedUtc",
                filter: "\"PurgedAt\" IS NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_AgentRuns_EndedUtc_Unpurged",
                table: "AgentRuns",
                column: "EndedUtc",
                filter: "\"PurgedAt\" IS NULL"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_WorkRequests_PurgedAt", table: "WorkRequests");

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_UpdatedUtc_Unpurged",
                table: "WorkRequests"
            );

            migrationBuilder.DropIndex(name: "IX_AgentRuns_EndedUtc_Unpurged", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "PurgedAt", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "PurgedAt", table: "AgentRuns");
        }
    }
}
