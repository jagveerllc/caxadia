using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WritingTogether : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Reactions_PostId_Kind_ProfileId",
                table: "Reactions");

            migrationBuilder.AddColumn<int>(
                name: "Choice",
                table: "Reactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EventAt",
                table: "Posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EventEndsAt",
                table: "Posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EventPlace",
                table: "Posts",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PollDays",
                table: "Posts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "PollOptions",
                table: "Posts",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NotificationsPushedAt",
                table: "Authors",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DraftComments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DraftComments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DraftComments_Authors_AuthorId",
                        column: x => x.AuthorId,
                        principalTable: "Authors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DraftComments_Posts_PostId",
                        column: x => x.PostId,
                        principalTable: "Posts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PostReads",
                columns: table => new
                {
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PostReads", x => x.PostId);
                    table.ForeignKey(
                        name: "FK_PostReads_Posts_PostId",
                        column: x => x.PostId,
                        principalTable: "Posts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PushDevices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    AddressHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Subscription = table.Column<string>(type: "text", nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PushPosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SendAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushPosts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PushPosts_PushDevices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "PushDevices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Reactions_PostId_Kind_ProfileId",
                table: "Reactions",
                columns: new[] { "PostId", "Kind", "ProfileId" })
                .Annotation("Npgsql:IndexInclude", new[] { "Choice" });

            migrationBuilder.CreateIndex(
                name: "IX_DraftComments_AuthorId",
                table: "DraftComments",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftComments_PostId_CreatedAt",
                table: "DraftComments",
                columns: new[] { "PostId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PushDevices_AddressHash",
                table: "PushDevices",
                column: "AddressHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushDevices_Subject",
                table: "PushDevices",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_PushPosts_DeviceId_CreatedAt",
                table: "PushPosts",
                columns: new[] { "DeviceId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PushPosts_SendAfter",
                table: "PushPosts",
                column: "SendAfter");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DraftComments");

            migrationBuilder.DropTable(
                name: "PostReads");

            migrationBuilder.DropTable(
                name: "PushPosts");

            migrationBuilder.DropTable(
                name: "PushDevices");

            migrationBuilder.DropIndex(
                name: "IX_Reactions_PostId_Kind_ProfileId",
                table: "Reactions");

            migrationBuilder.DropColumn(
                name: "Choice",
                table: "Reactions");

            migrationBuilder.DropColumn(
                name: "EventAt",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "EventEndsAt",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "EventPlace",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "PollDays",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "PollOptions",
                table: "Posts");

            migrationBuilder.DropColumn(
                name: "NotificationsPushedAt",
                table: "Authors");

            migrationBuilder.CreateIndex(
                name: "IX_Reactions_PostId_Kind_ProfileId",
                table: "Reactions",
                columns: new[] { "PostId", "Kind", "ProfileId" });
        }
    }
}
