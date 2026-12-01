using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class SharedRematchLobby : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RematchRoomId",
                schema: "games",
                table: "game_rooms",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_rooms_RematchRoomId",
                schema: "games",
                table: "game_rooms",
                column: "RematchRoomId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_game_rooms_game_rooms_RematchRoomId",
                schema: "games",
                table: "game_rooms",
                column: "RematchRoomId",
                principalSchema: "games",
                principalTable: "game_rooms",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_game_rooms_game_rooms_RematchRoomId",
                schema: "games",
                table: "game_rooms");

            migrationBuilder.DropIndex(
                name: "IX_game_rooms_RematchRoomId",
                schema: "games",
                table: "game_rooms");

            migrationBuilder.DropColumn(
                name: "RematchRoomId",
                schema: "games",
                table: "game_rooms");
        }
    }
}
