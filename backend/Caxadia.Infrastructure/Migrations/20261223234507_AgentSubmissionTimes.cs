using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgentSubmissionTimes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset[]>(
                name: "SubmittedAt",
                table: "AgentSettings",
                type: "timestamp with time zone[]",
                nullable: false,
                defaultValue: new DateTimeOffset[0]);

            // Keep the rolling budget through upgrade. Older waiting posts have only their creation time.
            migrationBuilder.Sql("""
                UPDATE "AgentSettings" AS a SET "SubmittedAt" = ARRAY(
                    SELECT COALESCE(p."PublishedAt", p."CreatedAt")
                    FROM "Posts" p
                    WHERE p."ActorId" = a."AgentId" AND p."ThreadPosition" = 0 AND p."Status" <> 'draft'
                      AND COALESCE(p."PublishedAt", p."CreatedAt") > CURRENT_TIMESTAMP - INTERVAL '24 hours'
                    ORDER BY COALESCE(p."PublishedAt", p."CreatedAt") DESC
                    LIMIT 1000
                )
                """);

            // Close existing visibility gaps left by partial edits on versions before this migration.
            // ThreadPosition distinguishes an author's continuation from an independent reply.
            migrationBuilder.Sql("""
                UPDATE "Posts" AS child SET "Audience" = 'team'
                FROM "Posts" AS root
                WHERE child."ThreadRootId" = root."Id" AND child."ThreadPosition" > 0
                    AND root."Audience" = 'team' AND child."Audience" = 'instance'
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                table: "AgentSettings");
        }
    }
}
