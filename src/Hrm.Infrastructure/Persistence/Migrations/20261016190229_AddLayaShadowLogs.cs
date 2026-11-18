using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLayaShadowLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LayaShadowLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false, defaultValue: new Guid("00000000-0000-0000-0000-000000000001")),
                    InputHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InputTitle = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    InputDescription = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    LayaTier = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    LayaConfidence = table.Column<double>(type: "double precision", nullable: true),
                    LayaRisk = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    LayaComplexity = table.Column<int>(type: "integer", nullable: true),
                    LayaDurationMs = table.Column<long>(type: "bigint", nullable: false),
                    LayaAvailable = table.Column<bool>(type: "boolean", nullable: false),
                    LlmTier = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    LlmConfidence = table.Column<double>(type: "double precision", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LayaShadowLogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LayaShadowLogs_CreatedUtc",
                table: "LayaShadowLogs",
                column: "CreatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_LayaShadowLogs_InputHash",
                table: "LayaShadowLogs",
                column: "InputHash");

            migrationBuilder.CreateIndex(
                name: "IX_LayaShadowLogs_TenantId",
                table: "LayaShadowLogs",
                column: "TenantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LayaShadowLogs");
        }
    }
}
