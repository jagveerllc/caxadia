using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgentSupervision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReplacedById",
                table: "Credentials");

            migrationBuilder.AddColumn<Guid>(
                name: "ApprovedById",
                table: "Posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeclineReason",
                table: "Posts",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "CreatedAt",
                table: "Credentials",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "AgentSettings",
                columns: table => new
                {
                    AgentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Approval = table.Column<string>(type: "text", nullable: false),
                    DailyPosts = table.Column<int>(type: "integer", nullable: false),
                    PausedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResponsibleId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentSettings", x => x.AgentId);
                    table.ForeignKey(
                        name: "FK_AgentSettings_Profiles_AgentId",
                        column: x => x.AgentId,
                        principalTable: "Profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // The agents there are go on as they did, and their team's first Owner answers for them.
            migrationBuilder.Sql("""
                INSERT INTO "AgentSettings" ("AgentId", "Approval", "DailyPosts", "ResponsibleId")
                SELECT a."Id", 'never', 100, (SELECT m."ProfileId" FROM "Memberships" m WHERE m."WorkspaceId" = a."WorkspaceId" AND m."Role" = 'Owner' ORDER BY m."ProfileId" LIMIT 1)
                FROM "Profiles" a WHERE a."Kind" = 'agent';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Posts_ActorId_CreatedAt",
                table: "Posts",
                columns: new[] { "ActorId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Posts_Waiting",
                table: "Posts",
                columns: new[] { "WorkspaceId", "CreatedAt" },
                filter: "\"Status\" = 'waiting' AND \"DeletedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgentSettings");

            migrationBuilder.DropIndex(
                name: "IX_Posts_ActorId_CreatedAt",
                table: "Posts");

            migrationBuilder.DropIndex(
                name: "IX_Posts_Waiting",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "ApprovedById",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "DeclineReason",
                table: "Posts");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "CreatedAt",
                table: "Credentials",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<Guid>(
                name: "ReplacedById",
                table: "Credentials",
                type: "uuid",
                nullable: true);
        }
    }
}
