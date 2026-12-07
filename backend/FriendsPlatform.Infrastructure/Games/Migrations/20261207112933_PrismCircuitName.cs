using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class PrismCircuitName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000014"),
                column: "Title",
                value: "Prism Circuit");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000014"),
                column: "Title",
                value: "FCM Wild Cards");
        }
    }
}
