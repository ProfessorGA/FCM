using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class TenSeatQuizAndWord : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000004"),
                column: "MaxPlayers",
                value: 10);

            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000005"),
                column: "MaxPlayers",
                value: 10);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000004"),
                column: "MaxPlayers",
                value: 4);

            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000005"),
                column: "MaxPlayers",
                value: 4);
        }
    }
}
