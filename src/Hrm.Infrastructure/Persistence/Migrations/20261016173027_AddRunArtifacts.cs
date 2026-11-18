using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRunArtifacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RunArtifacts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Truncated = table.Column<bool>(type: "boolean", nullable: false),
                    LastSequence = table.Column<long>(type: "bigint", nullable: false),
                    Sealed = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunArtifacts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RunArtifacts_TenantId_RunId_Name",
                table: "RunArtifacts",
                columns: new[] { "TenantId", "RunId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RunArtifacts_UpdatedUtc_Sealed",
                table: "RunArtifacts",
                columns: new[] { "UpdatedUtc", "Sealed" });

            migrationBuilder.CreateIndex(
                name: "IX_RunArtifacts_WorkRequestId",
                table: "RunArtifacts",
                column: "WorkRequestId");
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF (SELECT relrowsecurity FROM pg_class WHERE oid = '"WorkRequests"'::regclass) THEN
                    ALTER TABLE "RunArtifacts" ENABLE ROW LEVEL SECURITY;
                    CREATE POLICY hrm_tenant_isolation ON "RunArtifacts"
                      USING (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                      WITH CHECK (current_setting('app.bypass_rls', true) = 'on' OR "TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                    IF (SELECT relforcerowsecurity FROM pg_class WHERE oid = '"WorkRequests"'::regclass) THEN
                      ALTER TABLE "RunArtifacts" FORCE ROW LEVEL SECURITY;
                    END IF;
                  END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RunArtifacts");
        }
    }
}
