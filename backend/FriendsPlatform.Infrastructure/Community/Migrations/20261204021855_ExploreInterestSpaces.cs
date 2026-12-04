using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class ExploreInterestSpaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SpaceId",
                schema: "community",
                table: "posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "interest_spaces",
                schema: "community",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<byte[]>(type: "bytea", nullable: false),
                    Description = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ArchivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interest_spaces", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_posts_SpaceId_CreatedAt_Id",
                schema: "community",
                table: "posts",
                columns: new[] { "SpaceId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_interest_spaces_OwnerId_CreatedAt",
                schema: "community",
                table: "interest_spaces",
                columns: new[] { "OwnerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_interest_spaces_OwnerId_OperationId",
                schema: "community",
                table: "interest_spaces",
                columns: new[] { "OwnerId", "OperationId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_posts_interest_spaces_SpaceId",
                schema: "community",
                table: "posts",
                column: "SpaceId",
                principalSchema: "community",
                principalTable: "interest_spaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_posts_interest_spaces_SpaceId",
                schema: "community",
                table: "posts");

            migrationBuilder.DropTable(
                name: "interest_spaces",
                schema: "community");

            migrationBuilder.DropIndex(
                name: "IX_posts_SpaceId_CreatedAt_Id",
                schema: "community",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "SpaceId",
                schema: "community",
                table: "posts");
        }
    }
}
