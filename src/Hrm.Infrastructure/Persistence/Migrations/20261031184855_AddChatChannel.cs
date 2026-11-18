using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChatChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChatReplies_BindingId_RocketId",
                table: "ChatReplies");

            migrationBuilder.DropIndex(
                name: "IX_ChatBindings_ConnectionId_RoomId",
                table: "ChatBindings");

            migrationBuilder.AddColumn<string>(
                name: "Channel",
                table: "ChatBindings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "rocket");

            migrationBuilder.CreateIndex(
                name: "IX_ChatReplies_BindingId_RocketId",
                table: "ChatReplies",
                columns: new[] { "BindingId", "RocketId" },
                unique: true,
                filter: "\"RocketId\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_ChatBindings_Channel_ConnectionId_RoomId",
                table: "ChatBindings",
                columns: new[] { "Channel", "ConnectionId", "RoomId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChatReplies_BindingId_RocketId",
                table: "ChatReplies");

            migrationBuilder.DropIndex(
                name: "IX_ChatBindings_Channel_ConnectionId_RoomId",
                table: "ChatBindings");

            migrationBuilder.DropColumn(
                name: "Channel",
                table: "ChatBindings");

            migrationBuilder.CreateIndex(
                name: "IX_ChatReplies_BindingId_RocketId",
                table: "ChatReplies",
                columns: new[] { "BindingId", "RocketId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChatBindings_ConnectionId_RoomId",
                table: "ChatBindings",
                columns: new[] { "ConnectionId", "RoomId" },
                unique: true);
        }
    }
}
