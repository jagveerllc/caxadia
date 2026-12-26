using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Caxadia.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class NotificationsSeen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NotificationsSeenAt",
                table: "Profiles",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NotificationsSeenAt",
                table: "Profiles");
        }
    }
}
