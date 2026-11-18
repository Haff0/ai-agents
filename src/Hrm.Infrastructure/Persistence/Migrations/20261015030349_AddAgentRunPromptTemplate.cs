using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAgentRunPromptTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PromptTemplateId",
                table: "AgentRuns",
                type: "character varying(129)",
                maxLength: 129,
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "PromptTemplateVersion",
                table: "AgentRuns",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_AgentRuns_PromptTemplate",
                table: "AgentRuns",
                sql: "(\"PromptTemplateId\" IS NULL AND \"PromptTemplateVersion\" IS NULL) OR (\"PromptTemplateId\" IS NOT NULL AND \"PromptTemplateVersion\" IS NOT NULL AND \"PromptTemplateVersion\" > 0)"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AgentRuns_PromptTemplate",
                table: "AgentRuns"
            );

            migrationBuilder.DropColumn(name: "PromptTemplateId", table: "AgentRuns");

            migrationBuilder.DropColumn(name: "PromptTemplateVersion", table: "AgentRuns");
        }
    }
}
