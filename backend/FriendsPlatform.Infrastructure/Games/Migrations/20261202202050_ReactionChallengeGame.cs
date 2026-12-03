using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class ReactionChallengeGame : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reaction_signals",
                schema: "games",
                columns: table => new
                {
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reaction_signals", x => new { x.RoomId, x.Slot });
                    table.ForeignKey(
                        name: "FK_reaction_signals_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000012"),
                column: "Rules",
                value: "Everyone sees the same passage when the countdown ends. Type it and submit before time expires. The most correct characters win, with corrected typing speed breaking ties.");

            migrationBuilder.InsertData(
                schema: "games",
                table: "game_definitions",
                columns: new[] { "Id", "MaxPlayers", "MinPlayers", "Rules", "Slug", "SupportsSolo", "Title" },
                values: new object[] { new Guid("537fc273-6c17-4f6d-8ca7-000000000013"), 10, 2, "Wait for the random Go signal, then react once. Early presses are false starts. The fastest valid server-timed response wins.", "reaction-challenge", true, "Reaction Challenge" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reaction_signals",
                schema: "games");

            migrationBuilder.DeleteData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000013"));

            migrationBuilder.UpdateData(
                schema: "games",
                table: "game_definitions",
                keyColumn: "Id",
                keyValue: new Guid("537fc273-6c17-4f6d-8ca7-000000000012"),
                column: "Rules",
                value: "Everyone sees the same passage when the countdown ends. Type it and submit before time expires. Corrected typing speed determines the winner.");
        }
    }
}
