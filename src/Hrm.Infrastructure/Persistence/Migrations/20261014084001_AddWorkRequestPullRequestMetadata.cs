using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkRequestPullRequestMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PullRequestNumber",
                table: "WorkRequests",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PullRequestState",
                table: "WorkRequests",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "PullRequestUrl",
                table: "WorkRequests",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "PullRequestNumber", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "PullRequestState", table: "WorkRequests");

            migrationBuilder.DropColumn(name: "PullRequestUrl", table: "WorkRequests");
        }
    }
}
