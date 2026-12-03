using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class DrawAndGuessGame : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "games",
                table: "game_definitions",
                columns: new[] { "Id", "MaxPlayers", "MinPlayers", "Rules", "Slug", "SupportsSolo", "Title" },
                values: new object[] { new Guid("537fc273-6c17-4f6d-8ca7-000000000015"), 10, 2, "Take turns drawing a secret word. The first correct guess earns two points, and the drawer earns one. Practice drawing three prompts on your own.", "draw-and-guess", true, "Draw and Guess" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000015"));
        }
    }
}
