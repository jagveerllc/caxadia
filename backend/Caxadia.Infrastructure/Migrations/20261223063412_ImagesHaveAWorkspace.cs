using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ImagesHaveAWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MediaObjects_Workspaces_WorkspaceId",
                table: "MediaObjects");

            migrationBuilder.Sql("""
                UPDATE "MediaObjects" m SET "WorkspaceId" = a."WorkspaceId" FROM "Authors" a
                WHERE m."WorkspaceId" IS NULL AND a."Id" = m."UploaderId"
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "WorkspaceId",
                table: "MediaObjects",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "Part",
                table: "ExportBlobs",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 0);

            migrationBuilder.AddForeignKey(
                name: "FK_MediaObjects_Workspaces_WorkspaceId",
                table: "MediaObjects",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MediaObjects_Workspaces_WorkspaceId",
                table: "MediaObjects");

            migrationBuilder.AlterColumn<Guid>(
                name: "WorkspaceId",
                table: "MediaObjects",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<int>(
                name: "Part",
                table: "ExportBlobs",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddForeignKey(
                name: "FK_MediaObjects_Workspaces_WorkspaceId",
                table: "MediaObjects",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
