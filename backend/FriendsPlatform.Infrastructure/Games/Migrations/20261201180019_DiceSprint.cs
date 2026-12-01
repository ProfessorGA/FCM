using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class DiceSprint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "games",
                table: "game_definitions",
                columns: new[] { "Id", "MaxPlayers", "MinPlayers", "Rules", "Slug", "SupportsSolo", "Title" },
                values: new object[] { new Guid("537fc273-6c17-4f6d-8ca7-000000000008"), 8, 2, "Play three rounds. Roll one die to score its number, or roll two to score their sum. A one on either of two dice makes that roll worth zero. Highest total wins.", "dice-sprint", false, "Dice Sprint" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000008"));
        }
    }
}
