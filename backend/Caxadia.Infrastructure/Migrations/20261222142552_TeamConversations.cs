using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TeamConversations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ViewersCanReply",
                table: "Workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Posts_TeamConversations",
                table: "Posts",
                columns: new[] { "WorkspaceId", "PublishedAt", "Id" },
                descending: new[] { false, true, true },
                filter: "\"Audience\" = 'team' AND \"ReplyToId\" IS NULL AND \"Status\" = 'published' AND \"HiddenAt\" IS NULL AND \"DeletedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Posts_TeamConversations",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "ViewersCanReply",
                table: "Workspaces");
        }
    }
}
