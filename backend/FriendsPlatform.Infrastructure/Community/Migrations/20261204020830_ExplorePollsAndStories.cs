using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class ExplorePollsAndStories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                schema: "community",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "poll_options",
                schema: "community",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    Label = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_poll_options", x => x.Id);
                    table.ForeignKey(
                        name: "FK_poll_options_posts_PostId",
                        column: x => x.PostId,
                        principalSchema: "community",
                        principalTable: "posts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "poll_votes",
                schema: "community",
                columns: table => new
                {
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OptionId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_poll_votes", x => new { x.PostId, x.UserId });
                    table.ForeignKey(
                        name: "FK_poll_votes_poll_options_OptionId",
                        column: x => x.OptionId,
                        principalSchema: "community",
                        principalTable: "poll_options",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_posts_ExpiresAt",
                schema: "community",
                table: "posts",
                column: "ExpiresAt",
                filter: "\"ExpiresAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_poll_options_PostId_Order",
                schema: "community",
                table: "poll_options",
                columns: new[] { "PostId", "Order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_poll_votes_OptionId",
                schema: "community",
                table: "poll_votes",
                column: "OptionId");

            migrationBuilder.CreateIndex(
                name: "IX_poll_votes_UserId",
                schema: "community",
                table: "poll_votes",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "poll_votes",
                schema: "community");

            migrationBuilder.DropTable(
                name: "poll_options",
                schema: "community");

            migrationBuilder.DropIndex(
                name: "IX_posts_ExpiresAt",
                schema: "community",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                schema: "community",
                table: "posts");
        }
    }
}
