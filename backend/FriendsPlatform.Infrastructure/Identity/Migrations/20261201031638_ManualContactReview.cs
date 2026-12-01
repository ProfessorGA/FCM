using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Identity.Migrations
{
    /// <inheritdoc />
    public partial class ManualContactReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContactEmailCiphertext",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactPhoneCiphertext",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ContactSubmittedAt",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContactEmailCiphertext",
                table: "users");

            migrationBuilder.DropColumn(
                name: "ContactPhoneCiphertext",
                table: "users");

            migrationBuilder.DropColumn(
                name: "ContactSubmittedAt",
                table: "users");
        }
    }
}
