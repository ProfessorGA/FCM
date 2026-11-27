using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class ConsentedAnalytics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DurationSeconds",
                schema: "social",
                table: "activity_events",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "guest_sessions",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Browser = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    OperatingSystem = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guest_sessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "guest_activity_events",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GuestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Page = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DurationSeconds = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_guest_activity_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_guest_activity_events_guest_sessions_GuestId",
                        column: x => x.GuestId,
                        principalSchema: "social",
                        principalTable: "guest_sessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_guest_activity_events_GuestId_CreatedAt",
                schema: "social",
                table: "guest_activity_events",
                columns: new[] { "GuestId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_guest_sessions_ExpiresAt",
                schema: "social",
                table: "guest_sessions",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_guest_sessions_TokenHash",
                schema: "social",
                table: "guest_sessions",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "guest_activity_events",
                schema: "social");

            migrationBuilder.DropTable(
                name: "guest_sessions",
                schema: "social");

            migrationBuilder.DropColumn(
                name: "DurationSeconds",
                schema: "social",
                table: "activity_events");
        }
    }
}
