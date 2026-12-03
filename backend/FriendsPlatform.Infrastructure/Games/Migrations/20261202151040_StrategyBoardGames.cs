using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class StrategyBoardGames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "games",
                table: "game_definitions",
                columns: new[] { "Id", "MaxPlayers", "MinPlayers", "Rules", "Slug", "SupportsSolo", "Title" },
                values: new object[,]
                {
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000009"), 2, 2, "Checkmate the opposing king. Select a piece to see its legal destinations. Castling, en passant, promotion and position-based draws are supported.", "chess", true, "Chess" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000010"), 2, 2, "English draughts. Move diagonally and take every available jump in your chosen capture sequence. Reach the far row to crown a king. Win by leaving your opponent without a legal move.", "checkers", true, "Checkers" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000009"));

            migrationBuilder.DeleteData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000010"));
        }
    }
}
