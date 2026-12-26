using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Threads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Posts_AuthorFeed",
                table: "Posts");

            migrationBuilder.AddColumn<int>(
                name: "ThreadPosition",
                table: "Posts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_Posts_AuthorFeed",
                table: "Posts",
                columns: new[] { "AuthorId", "PublishedAt", "Id" },
                descending: new[] { false, true, true },
                filter: "\"Status\" = 'published' AND \"HiddenAt\" IS NULL AND \"DeletedAt\" IS NULL")
                .Annotation("Npgsql:IndexInclude", new[] { "ThreadPosition" });

            migrationBuilder.CreateIndex(
                name: "IX_Posts_Threads",
                table: "Posts",
                columns: new[] { "ThreadRootId", "ThreadPosition" },
                filter: "\"ThreadPosition\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Posts_AuthorFeed",
                table: "Posts");

            migrationBuilder.DropIndex(
                name: "IX_Posts_Threads",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "ThreadPosition",
                table: "Posts");

            migrationBuilder.CreateIndex(
                name: "IX_Posts_AuthorFeed",
                table: "Posts",
                columns: new[] { "AuthorId", "PublishedAt", "Id" },
                descending: new[] { false, true, true },
                filter: "\"Status\" = 'published' AND \"HiddenAt\" IS NULL AND \"DeletedAt\" IS NULL");
        }
    }
}
