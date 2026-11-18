using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <summary>Persistent tenant-isolated code indexing jobs and per-repository commit state (plan 010).</summary>
    public partial class AddCodeIndex : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "UseCodeContext",
                table: "WorkRequests",
                type: "boolean",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "CodeIndexJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepoUrl = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: false
                    ),
                    RepoKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Branch = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: false
                    ),
                    Collection = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    FullRequested = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(
                        type: "character varying(32)",
                        maxLength: 32,
                        nullable: false
                    ),
                    FromCommit = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    ToCommit = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    RanFull = table.Column<bool>(type: "boolean", nullable: false),
                    FilesScanned = table.Column<int>(type: "integer", nullable: false),
                    FilesIndexed = table.Column<int>(type: "integer", nullable: false),
                    FilesUnchanged = table.Column<int>(type: "integer", nullable: false),
                    FilesSkipped = table.Column<int>(type: "integer", nullable: false),
                    FilesDeleted = table.Column<int>(type: "integer", nullable: false),
                    FilesTruncated = table.Column<int>(type: "integer", nullable: false),
                    ChunksUpserted = table.Column<int>(type: "integer", nullable: false),
                    ChunksUnchanged = table.Column<int>(type: "integer", nullable: false),
                    ChunksRemoved = table.Column<int>(type: "integer", nullable: false),
                    ChunksSkippedSecret = table.Column<int>(type: "integer", nullable: false),
                    EmbeddingTexts = table.Column<int>(type: "integer", nullable: false),
                    EmbeddingChars = table.Column<long>(type: "bigint", nullable: false),
                    EmbeddingTokensEstimated = table.Column<long>(type: "bigint", nullable: false),
                    DurationMs = table.Column<long>(type: "bigint", nullable: true),
                    Error = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                    CreatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    UpdatedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    StartedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    CompletedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeIndexJobs", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "CodeIndexStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepoUrl = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: false
                    ),
                    RepoKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Branch = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: false
                    ),
                    Collection = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: false
                    ),
                    LastIndexedCommit = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    LastIndexedUtc = table.Column<DateTime>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    LastChunksUpserted = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodeIndexStates", x => x.Id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CodeIndexJobs_ProjectId_CreatedUtc",
                table: "CodeIndexJobs",
                columns: new[] { "ProjectId", "CreatedUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CodeIndexJobs_ProjectId_RepoKey_Branch_Status",
                table: "CodeIndexJobs",
                columns: new[] { "ProjectId", "RepoKey", "Branch", "Status" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CodeIndexJobs_TenantId",
                table: "CodeIndexJobs",
                column: "TenantId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_CodeIndexStates_ProjectId_RepoKey_Branch",
                table: "CodeIndexStates",
                columns: new[] { "ProjectId", "RepoKey", "Branch" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_CodeIndexStates_TenantId",
                table: "CodeIndexStates",
                column: "TenantId"
            );
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "UseCodeContext", table: "WorkRequests");

            migrationBuilder.DropTable(name: "CodeIndexStates");
            migrationBuilder.DropTable(name: "CodeIndexJobs");
        }
    }
}
