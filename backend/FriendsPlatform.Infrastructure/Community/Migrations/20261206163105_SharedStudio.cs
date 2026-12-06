using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class SharedStudio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "studio_boards",
                schema: "community",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    GuestId = table.Column<Guid>(type: "uuid", nullable: true),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Sequence = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_boards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "studio_strokes",
                schema: "community",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BoardId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Ink = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_strokes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_studio_strokes_studio_boards_BoardId",
                        column: x => x.BoardId,
                        principalSchema: "community",
                        principalTable: "studio_boards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_studio_boards_GuestId_ClosedAt",
                schema: "community",
                table: "studio_boards",
                columns: new[] { "GuestId", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_studio_boards_OwnerId_ClosedAt",
                schema: "community",
                table: "studio_boards",
                columns: new[] { "OwnerId", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_studio_boards_OwnerId_OperationId",
                schema: "community",
                table: "studio_boards",
                columns: new[] { "OwnerId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_studio_strokes_AuthorId",
                schema: "community",
                table: "studio_strokes",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_studio_strokes_BoardId_AuthorId_OperationId",
                schema: "community",
                table: "studio_strokes",
                columns: new[] { "BoardId", "AuthorId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_studio_strokes_BoardId_Sequence",
                schema: "community",
                table: "studio_strokes",
                columns: new[] { "BoardId", "Sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "studio_strokes",
                schema: "community");

            migrationBuilder.DropTable(
                name: "studio_boards",
                schema: "community");
        }
    }
}
