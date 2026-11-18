using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectMemoryNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_Projects_TenantId_Id",
                table: "Projects",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateTable(
                name: "ProjectMemoryNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    SourceRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectMemoryNotes", x => x.Id);
                    table.CheckConstraint("CK_ProjectMemory_Approval", "\"Status\" <> 'approved' OR (\"ApprovedBy\" IS NOT NULL AND \"ApprovedUtc\" IS NOT NULL)");
                    table.CheckConstraint("CK_ProjectMemory_Revision", "\"Revision\" > 0");
                    table.CheckConstraint("CK_ProjectMemory_Source", "\"Source\" IN ('manual','suggested')");
                    table.CheckConstraint("CK_ProjectMemory_Status", "\"Status\" IN ('pending','approved','retired')");
                    table.ForeignKey(
                        name: "FK_ProjectMemoryNotes_Projects_TenantId_ProjectId",
                        columns: x => new { x.TenantId, x.ProjectId },
                        principalTable: "Projects",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMemoryNotes_TenantId_ProjectId_Fingerprint",
                table: "ProjectMemoryNotes",
                columns: new[] { "TenantId", "ProjectId", "Fingerprint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMemoryNotes_TenantId_ProjectId_Status_CreatedUtc",
                table: "ProjectMemoryNotes",
                columns: new[] { "TenantId", "ProjectId", "Status", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectMemoryNotes");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Projects_TenantId_Id",
                table: "Projects");
        }
    }
}
