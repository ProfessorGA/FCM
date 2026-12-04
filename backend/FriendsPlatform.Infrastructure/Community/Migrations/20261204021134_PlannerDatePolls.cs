using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class PlannerDatePolls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DateDecidedAt",
                schema: "community",
                table: "planner_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InitialStartsAt",
                schema: "community",
                table: "planner_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset[]>(
                name: "ProposedDates",
                schema: "community",
                table: "planner_events",
                type: "timestamp with time zone[]",
                nullable: false,
                defaultValue: new DateTimeOffset[0]);

            migrationBuilder.CreateTable(
                name: "planner_date_votes",
                schema: "community",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_planner_date_votes", x => new { x.EventId, x.UserId });
                    table.ForeignKey(
                        name: "FK_planner_date_votes_planner_rsvps_EventId_UserId",
                        columns: x => new { x.EventId, x.UserId },
                        principalSchema: "community",
                        principalTable: "planner_rsvps",
                        principalColumns: new[] { "EventId", "UserId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_planner_date_votes_UserId",
                schema: "community",
                table: "planner_date_votes",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "planner_date_votes",
                schema: "community");

            migrationBuilder.DropColumn(
                name: "DateDecidedAt",
                schema: "community",
                table: "planner_events");

            migrationBuilder.DropColumn(
                name: "InitialStartsAt",
                schema: "community",
                table: "planner_events");

            migrationBuilder.DropColumn(
                name: "ProposedDates",
                schema: "community",
                table: "planner_events");
        }
    }
}
