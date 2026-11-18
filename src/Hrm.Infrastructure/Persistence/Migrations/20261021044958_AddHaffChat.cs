using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHaffChat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ChatBindings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RoomId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RoomKind = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceivePaused = table.Column<bool>(type: "boolean", nullable: false),
                    SendPaused = table.Column<bool>(type: "boolean", nullable: false),
                    Disconnected = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CheckpointUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextPollUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    Failures = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatBindings", x => x.Id);
                    table.UniqueConstraint("AK_ChatBindings_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_ChatBindings_Projects_TenantId_ProjectId",
                        columns: x => new { x.TenantId, x.ProjectId },
                        principalTable: "Projects",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ChatTenantLeases",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    UntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatTenantLeases", x => x.TenantId);
                });

            migrationBuilder.CreateTable(
                name: "ChatConversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    RootId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ResetUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatConversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChatConversations_ChatBindings_TenantId_BindingId",
                        columns: x => new { x.TenantId, x.BindingId },
                        principalTable: "ChatBindings",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChatGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    RocketUserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SubjectId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Support = table.Column<bool>(type: "boolean", nullable: false),
                    ProjectRead = table.Column<bool>(type: "boolean", nullable: false),
                    WorkCreate = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatGrants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChatGrants_ChatBindings_TenantId_BindingId",
                        columns: x => new { x.TenantId, x.BindingId },
                        principalTable: "ChatBindings",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChatTurns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RootId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ActorId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    SubjectId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    MessageUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ProtectedText = table.Column<string>(type: "text", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ReservedUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    InputTokens = table.Column<long>(type: "bigint", nullable: true),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: true),
                    Model = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    PromptHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    WorkRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    WorkStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    IsProposal = table.Column<bool>(type: "boolean", nullable: false),
                    ConfirmationExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatTurns", x => x.Id);
                    table.UniqueConstraint("AK_ChatTurns_TenantId_BindingId_Id", x => new { x.TenantId, x.BindingId, x.Id });
                    table.ForeignKey(
                        name: "FK_ChatTurns_ChatBindings_TenantId_BindingId",
                        columns: x => new { x.TenantId, x.BindingId },
                        principalTable: "ChatBindings",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChatReplies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    BindingId = table.Column<Guid>(type: "uuid", nullable: false),
                    TurnId = table.Column<Guid>(type: "uuid", nullable: false),
                    Part = table.Column<int>(type: "integer", nullable: false),
                    RocketId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ProtectedText = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatReplies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChatReplies_ChatTurns_TenantId_BindingId_TurnId",
                        columns: x => new { x.TenantId, x.BindingId, x.TurnId },
                        principalTable: "ChatTurns",
                        principalColumns: new[] { "TenantId", "BindingId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChatBindings_ConnectionId_RoomId",
                table: "ChatBindings",
                columns: new[] { "ConnectionId", "RoomId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatBindings_TenantId_NextPollUtc",
                table: "ChatBindings",
                columns: new[] { "TenantId", "NextPollUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatBindings_TenantId_ProjectId",
                table: "ChatBindings",
                columns: new[] { "TenantId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatConversations_BindingId_RootId",
                table: "ChatConversations",
                columns: new[] { "BindingId", "RootId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatConversations_TenantId_BindingId",
                table: "ChatConversations",
                columns: new[] { "TenantId", "BindingId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatGrants_BindingId_RocketUserId",
                table: "ChatGrants",
                columns: new[] { "BindingId", "RocketUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatGrants_TenantId_BindingId",
                table: "ChatGrants",
                columns: new[] { "TenantId", "BindingId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatReplies_BindingId_NextAttemptUtc",
                table: "ChatReplies",
                columns: new[] { "BindingId", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatReplies_BindingId_RocketId",
                table: "ChatReplies",
                columns: new[] { "BindingId", "RocketId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatReplies_TenantId_BindingId_TurnId",
                table: "ChatReplies",
                columns: new[] { "TenantId", "BindingId", "TurnId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatReplies_TurnId_Part",
                table: "ChatReplies",
                columns: new[] { "TurnId", "Part" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatTurns_BindingId_MessageId",
                table: "ChatTurns",
                columns: new[] { "BindingId", "MessageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatTurns_BindingId_MessageUtc_MessageId",
                table: "ChatTurns",
                columns: new[] { "BindingId", "MessageUtc", "MessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatTurns_TenantId_CreatedUtc",
                table: "ChatTurns",
                columns: new[] { "TenantId", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ChatConversations");

            migrationBuilder.DropTable(
                name: "ChatGrants");

            migrationBuilder.DropTable(
                name: "ChatReplies");

            migrationBuilder.DropTable(
                name: "ChatTenantLeases");

            migrationBuilder.DropTable(
                name: "ChatTurns");

            migrationBuilder.DropTable(
                name: "ChatBindings");
        }
    }
}
