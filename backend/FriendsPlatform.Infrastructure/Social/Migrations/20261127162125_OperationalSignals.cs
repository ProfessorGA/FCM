using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class OperationalSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ConversationId",
                schema: "social",
                table: "push_outbox",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Messages",
                schema: "social",
                table: "notification_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Browser",
                schema: "social",
                table: "activity_events",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OperatingSystem",
                schema: "social",
                table: "activity_events",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_push_outbox_UserId_Category_CreatedAt",
                schema: "social",
                table: "push_outbox",
                columns: new[] { "UserId", "Category", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_push_outbox_UserId_Category_CreatedAt",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropColumn(
                name: "ConversationId",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropColumn(
                name: "Messages",
                schema: "social",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "Browser",
                schema: "social",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "OperatingSystem",
                schema: "social",
                table: "activity_events");
        }
    }
}
