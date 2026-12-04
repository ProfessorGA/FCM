using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Community.Migrations
{
    /// <inheritdoc />
    public partial class PlannerReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReminderAt",
                schema: "community",
                table: "planner_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReminderMinutes",
                schema: "community",
                table: "planner_events",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReminderSentAt",
                schema: "community",
                table: "planner_events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_planner_events_ReminderAt",
                schema: "community",
                table: "planner_events",
                column: "ReminderAt",
                filter: "\"ReminderAt\" IS NOT NULL AND \"ReminderSentAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_planner_events_ReminderAt",
                schema: "community",
                table: "planner_events");

            migrationBuilder.DropColumn(
                name: "ReminderAt",
                schema: "community",
                table: "planner_events");

            migrationBuilder.DropColumn(
                name: "ReminderMinutes",
                schema: "community",
                table: "planner_events");

            migrationBuilder.DropColumn(
                name: "ReminderSentAt",
                schema: "community",
                table: "planner_events");
        }
    }
}
