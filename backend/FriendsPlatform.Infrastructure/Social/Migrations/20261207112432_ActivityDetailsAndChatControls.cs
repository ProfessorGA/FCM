using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class ActivityDetailsAndChatControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ChatUploadsPaused",
                schema: "social",
                table: "platform_policy",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ConversationId",
                schema: "social",
                table: "activity_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PeerId",
                schema: "social",
                table: "activity_events",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChatUploadsPaused",
                schema: "social",
                table: "platform_policy");

            migrationBuilder.DropColumn(
                name: "ConversationId",
                schema: "social",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "PeerId",
                schema: "social",
                table: "activity_events");
        }
    }
}
