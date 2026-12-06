using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class ExplorePhotoSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PhotoExpiresAt",
                schema: "community",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "explore_photo_reservations",
                schema: "community",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuoteVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    Audience = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Caption = table.Column<byte[]>(type: "bytea", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_explore_photo_reservations", x => x.Id);
                    table.CheckConstraint("explore_photo_upload_size", "\"Bytes\" BETWEEN 1 AND 1000000");
                });

            migrationBuilder.CreateTable(
                name: "explore_photos",
                schema: "community",
                columns: table => new
                {
                    PostId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    Payload = table.Column<byte[]>(type: "bytea", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_explore_photos", x => x.PostId);
                    table.CheckConstraint("explore_photo_size", "\"Bytes\" BETWEEN 1 AND 1000000");
                    table.ForeignKey(
                        name: "FK_explore_photos_posts_PostId",
                        column: x => x.PostId,
                        principalSchema: "community",
                        principalTable: "posts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_explore_photo_reservations_ExpiresAt",
                schema: "community",
                table: "explore_photo_reservations",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_explore_photo_reservations_OwnerId_OperationId",
                schema: "community",
                table: "explore_photo_reservations",
                columns: new[] { "OwnerId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_explore_photos_ExpiresAt",
                schema: "community",
                table: "explore_photos",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_explore_photos_OwnerId",
                schema: "community",
                table: "explore_photos",
                column: "OwnerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "explore_photo_reservations",
                schema: "community");

            migrationBuilder.DropTable(
                name: "explore_photos",
                schema: "community");

            migrationBuilder.DropColumn(
                name: "PhotoExpiresAt",
                schema: "community",
                table: "posts");
        }
    }
}
