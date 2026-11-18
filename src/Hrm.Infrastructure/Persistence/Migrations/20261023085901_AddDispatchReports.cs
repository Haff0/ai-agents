using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDispatchReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DispatchReports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ReportJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DispatchReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DispatchReports_WorkRequests_TenantId_WorkRequestId",
                        columns: x => new { x.TenantId, x.WorkRequestId },
                        principalTable: "WorkRequests",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DispatchReports_TenantId_WorkRequestId",
                table: "DispatchReports",
                columns: new[] { "TenantId", "WorkRequestId" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE "DispatchReports" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "DispatchReports" FORCE ROW LEVEL SECURITY;
                CREATE POLICY hrm_tenant_isolation ON "DispatchReports"
                USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DispatchReports");
        }
    }
}
