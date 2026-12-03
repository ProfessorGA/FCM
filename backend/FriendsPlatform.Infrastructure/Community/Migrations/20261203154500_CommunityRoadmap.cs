using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class CommunityRoadmap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "roadmap_items",
                schema: "community",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Title = table.Column<byte[]>(type: "bytea", nullable: false),
                    Details = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReleasedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roadmap_items", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "roadmap_votes",
                schema: "community",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roadmap_votes", x => new { x.ItemId, x.UserId });
                    table.ForeignKey(
                        name: "FK_roadmap_votes_roadmap_items_ItemId",
                        column: x => x.ItemId,
                        principalSchema: "community",
                        principalTable: "roadmap_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_roadmap_items_AuthorId_OperationId",
                schema: "community",
                table: "roadmap_items",
                columns: new[] { "AuthorId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_roadmap_items_CreatedAt_Id",
                schema: "community",
                table: "roadmap_items",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_roadmap_votes_UserId",
                schema: "community",
                table: "roadmap_votes",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "roadmap_votes",
                schema: "community");

            migrationBuilder.DropTable(
                name: "roadmap_items",
                schema: "community");
        }
    }
}
