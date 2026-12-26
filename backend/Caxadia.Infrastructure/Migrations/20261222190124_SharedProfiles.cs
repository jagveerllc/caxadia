using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <summary>
    /// The handle, name, picture, follows and blocks of people, teams and agents are in Accounts now, the same for every app.
    /// "Profiles" and "ProfileRelations" are the copies of them. What only this app knows about somebody stays in "Authors",
    /// and everything here names them by their id in Accounts. Mutes stay, and the old handles, names, follows and blocks go.
    /// </summary>
    public partial class SharedProfiles : Migration
    {
        // Every column that names somebody.
        private static readonly (string Table, string Column)[] Named =
        [
            ("Authors", "Id"), ("Workspaces", "ProfileId"), ("Memberships", "ProfileId"),
            ("Posts", "AuthorId"), ("Posts", "ActorId"), ("Posts", "AgentId"), ("Posts", "ScheduledById"), ("Posts", "ApprovedById"),
            ("ArticleRevisions", "ActorId"), ("Mentions", "ProfileId"), ("Reactions", "ProfileId"), ("MediaObjects", "UploaderId"),
            ("Notifications", "RecipientId"), ("Notifications", "ActorId"), ("Notifications", "AddresseeId"),
            ("NotificationPreferences", "ProfileId"), ("MutedWords", "ProfileId"),
            ("AgentSettings", "AgentId"), ("AgentSettings", "ResponsibleId"), ("AgentFeeds", "AgentId"), ("Credentials", "AgentId"),
            ("PersonalTokens", "ProfileId"), ("Exports", "RequestedById"),
            ("ChatConversations", "ProfileId"), ("ChatActions", "ActorId"), ("Audit", "ActorId"),
        ];

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "RetiredHandles");
            migrationBuilder.DropForeignKey(name: "FK_Relationships_Profiles_SourceId", table: "Relationships");
            migrationBuilder.DropForeignKey(name: "FK_Relationships_Profiles_TargetId", table: "Relationships");
            migrationBuilder.DropForeignKey(name: "FK_AgentFeeds_Profiles_AgentId", table: "AgentFeeds");
            migrationBuilder.DropForeignKey(name: "FK_AgentSettings_Profiles_AgentId", table: "AgentSettings");
            migrationBuilder.DropForeignKey(name: "FK_Credentials_Profiles_AgentId", table: "Credentials");
            migrationBuilder.DropForeignKey(name: "FK_Exports_Profiles_RequestedById", table: "Exports");
            migrationBuilder.DropForeignKey(name: "FK_MediaObjects_Profiles_AvatarOfProfileId", table: "MediaObjects");
            migrationBuilder.DropForeignKey(name: "FK_MediaObjects_Profiles_UploaderId", table: "MediaObjects");
            migrationBuilder.DropForeignKey(name: "FK_Memberships_Profiles_ProfileId", table: "Memberships");
            migrationBuilder.DropForeignKey(name: "FK_Mentions_Profiles_ProfileId", table: "Mentions");
            migrationBuilder.DropForeignKey(name: "FK_MutedWords_Profiles_ProfileId", table: "MutedWords");
            migrationBuilder.DropForeignKey(name: "FK_NotificationPreferences_Profiles_ProfileId", table: "NotificationPreferences");
            migrationBuilder.DropForeignKey(name: "FK_PersonalTokens_Profiles_ProfileId", table: "PersonalTokens");
            migrationBuilder.DropForeignKey(name: "FK_PersonalTokens_Memberships_WorkspaceId_ProfileId", table: "PersonalTokens");
            migrationBuilder.DropForeignKey(name: "FK_Posts_Profiles_AuthorId", table: "Posts");
            migrationBuilder.DropForeignKey(name: "FK_Reactions_Profiles_ProfileId", table: "Reactions");

            migrationBuilder.Sql("""
                ALTER TABLE "Profiles" RENAME TO "Authors";
                ALTER TABLE "Authors" RENAME CONSTRAINT "PK_Profiles" TO "PK_Authors";
                ALTER INDEX "IX_Profiles_Subject" RENAME TO "IX_Authors_Subject";
                ALTER TABLE "DeletedTeams" RENAME COLUMN "ExternalId" TO "ProfileId";

                CREATE TEMP TABLE "NewIds" ON COMMIT DROP AS
                    SELECT a."Id"::text AS "Old", COALESCE(CASE WHEN a."Kind" = 'agent' THEN a."AgentExternalId" ELSE w."ExternalId" END, a."Id"::text) AS "New"
                    FROM "Authors" a LEFT JOIN "Workspaces" w ON w."ProfileId" = a."Id";

                -- What owns an agent's channel keeps its id.
                ALTER TABLE "AgentSettings" ADD "ChannelId" uuid;
                UPDATE "AgentSettings" SET "ChannelId" = "AgentId";
                ALTER TABLE "AgentSettings" ALTER COLUMN "ChannelId" SET NOT NULL;
                """);
            foreach (var (table, column) in Named)
                migrationBuilder.Sql($"""
                    ALTER TABLE "{table}" ALTER COLUMN "{column}" TYPE character varying(64);
                    UPDATE "{table}" SET "{column}" = n."New" FROM "NewIds" n WHERE "{column}" = n."Old";
                    """);
            migrationBuilder.Sql("""
                UPDATE "Audit" SET "Target" = n."New" FROM "NewIds" n WHERE "Target" = n."Old";
                """);

            migrationBuilder.Sql("""
                UPDATE "Authors" SET "Kind" = 'person' WHERE "Kind" = 'human';
                ALTER TABLE "Authors" ALTER COLUMN "Kind" TYPE character varying(10);
                ALTER TABLE "Authors" DROP COLUMN "Handle", DROP COLUMN "DisplayName", DROP COLUMN "Bio", DROP COLUMN "AgentExternalId",
                    DROP COLUMN "HiddenUntilFirstPost", DROP COLUMN "SuspendedAt", DROP COLUMN "DeactivatedAt";
                UPDATE "Workspaces" SET "Slug" = '' WHERE "Slug" IS NULL;
                ALTER TABLE "Workspaces" DROP COLUMN "ExternalId", ALTER COLUMN "Slug" SET NOT NULL;
                """);

            migrationBuilder.CreateTable(
                name: "Mutes",
                columns: table => new
                {
                    SourceId = table.Column<string>(type: "character varying(64)", nullable: false),
                    TargetId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Mutes", x => new { x.SourceId, x.TargetId });
                    table.ForeignKey(
                        name: "FK_Mutes_Authors_SourceId",
                        column: x => x.SourceId,
                        principalTable: "Authors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                INSERT INTO "Mutes" ("SourceId", "TargetId", "CreatedAt")
                    SELECT s."New", t."New", r."CreatedAt" FROM "Relationships" r
                    JOIN "NewIds" s ON s."Old" = r."SourceId"::text JOIN "NewIds" t ON t."Old" = r."TargetId"::text
                    WHERE r."Kind" = 'mute';
                """);
            migrationBuilder.DropTable(name: "Relationships");

            // Pictures of people are uploads without a post now, which the cleanup job deletes with their files.
            migrationBuilder.DropColumn(name: "AvatarOfProfileId", table: "MediaObjects");

            migrationBuilder.CreateTable(
                name: "Profiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Sub = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    TeamId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Handle = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    OldHandles = table.Column<List<string>>(type: "text[]", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Bio = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Links = table.Column<List<string>>(type: "text[]", nullable: false),
                    Picture = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Hidden = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Profiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProfileRelations",
                columns: table => new
                {
                    SourceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TargetId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MadeHere = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProfileRelations", x => new { x.SourceId, x.Kind, x.TargetId });
                });

            migrationBuilder.CreateIndex(name: "IX_Workspaces_ProfileId", table: "Workspaces", column: "ProfileId", unique: true);
            migrationBuilder.CreateIndex(name: "IX_Workspaces_Slug", table: "Workspaces", column: "Slug");
            migrationBuilder.CreateIndex(name: "IX_Posts_AgentId", table: "Posts", column: "AgentId", filter: "\"AgentId\" IS NOT NULL");
            migrationBuilder.CreateIndex(name: "IX_MediaObjects_CreatedAt", table: "MediaObjects", column: "CreatedAt", filter: "\"PostId\" IS NULL");
            migrationBuilder.CreateIndex(name: "IX_ProfileRelations_TargetId_Kind", table: "ProfileRelations", columns: ["TargetId", "Kind"]);
            migrationBuilder.CreateIndex(name: "IX_Profiles_Handle", table: "Profiles", column: "Handle");
            migrationBuilder.CreateIndex(name: "IX_Profiles_Picture", table: "Profiles", column: "Picture");
            migrationBuilder.CreateIndex(name: "IX_Profiles_Sub", table: "Profiles", column: "Sub");
            migrationBuilder.CreateIndex(name: "IX_Profiles_TeamId", table: "Profiles", column: "TeamId", filter: "\"TeamId\" IS NOT NULL");
            migrationBuilder.CreateIndex(name: "IX_Profiles_Hidden", table: "Profiles", column: "Id", filter: "\"Hidden\"");

            // Search for people. The one for names is outside the EF model (Persistence/ScaleConfiguration.cs says why).
            migrationBuilder.Sql("""
                CREATE INDEX "IX_Profiles_Handle_Trigram" ON "Profiles" USING gin ("Handle" gin_trgm_ops);
                CREATE INDEX "IX_Profiles_Name_Trigram" ON "Profiles" USING gin (lower("Name") gin_trgm_ops);
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_AgentFeeds_Authors_AgentId",
                table: "AgentFeeds",
                column: "AgentId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_AgentSettings_Authors_AgentId",
                table: "AgentSettings",
                column: "AgentId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Credentials_Authors_AgentId",
                table: "Credentials",
                column: "AgentId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Exports_Authors_RequestedById",
                table: "Exports",
                column: "RequestedById",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MediaObjects_Authors_UploaderId",
                table: "MediaObjects",
                column: "UploaderId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Memberships_Authors_ProfileId",
                table: "Memberships",
                column: "ProfileId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Mentions_Authors_ProfileId",
                table: "Mentions",
                column: "ProfileId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_MutedWords_Authors_ProfileId",
                table: "MutedWords",
                column: "ProfileId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_NotificationPreferences_Authors_ProfileId",
                table: "NotificationPreferences",
                column: "ProfileId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_PersonalTokens_Memberships_WorkspaceId_ProfileId",
                table: "PersonalTokens",
                columns: ["WorkspaceId", "ProfileId"],
                principalTable: "Memberships",
                principalColumns: ["WorkspaceId", "ProfileId"],
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_PersonalTokens_Authors_ProfileId",
                table: "PersonalTokens",
                column: "ProfileId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Posts_Authors_AuthorId",
                table: "Posts",
                column: "AuthorId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Reactions_Authors_ProfileId",
                table: "Reactions",
                column: "ProfileId",
                principalTable: "Authors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <summary>There is no way back: the old handles, names and follows are gone.</summary>
        protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException();
    }
}
