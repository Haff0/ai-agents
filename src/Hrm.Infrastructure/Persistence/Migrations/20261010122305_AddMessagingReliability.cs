using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMessagingReliability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "WorkRequests",
                type: "integer",
                nullable: false,
                defaultValue: 0
            );

            migrationBuilder.AddColumn<DateTime>(
                name: "LeaseExpiresUtc",
                table: "WorkRequests",
                type: "timestamp with time zone",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "LeaseOwner",
                table: "WorkRequests",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true
            );

            migrationBuilder.AddColumn<Guid>(
                name: "Version",
                table: "WorkRequests",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000")
            );

            migrationBuilder.CreateTable(
                name: "OutboxMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    RoutingKey = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    CorrelationId = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    CreatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ProcessedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    LastError = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessages", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "ProcessedMessages",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Consumer = table.Column<string>(
                        type: "character varying(128)",
                        maxLength: 128,
                        nullable: false
                    ),
                    ProcessedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedMessages", x => new { x.MessageId, x.Consumer });
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WorkRequests_Status_LeaseExpiresUtc",
                table: "WorkRequests",
                columns: new[] { "Status", "LeaseExpiresUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_CreatedUtc",
                table: "OutboxMessages",
                column: "CreatedUtc"
            );

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_ProcessedUtc_NextAttemptUtc",
                table: "OutboxMessages",
                columns: new[] { "ProcessedUtc", "NextAttemptUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedMessages_ProcessedUtc",
                table: "ProcessedMessages",
                column: "ProcessedUtc"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "OutboxMessages");

            migrationBuilder.DropTable(name: "ProcessedMessages");

            migrationBuilder.DropIndex(
                name: "IX_WorkRequests_Status_LeaseExpiresUtc",
                table: "WorkRequests"
            );

            migrationBuilder.DropColumn(name: "Attempts", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "LeaseExpiresUtc", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "LeaseOwner", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "Version", table: "WorkRequests");
        }
    }
}
