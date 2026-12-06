using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class AccountAndGamePush : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GameInvitationId",
                schema: "social",
                table: "push_outbox",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Account",
                schema: "social",
                table: "notification_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "GameInvites",
                schema: "social",
                table: "notification_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ReferenceId",
                schema: "social",
                table: "delivery_outbox",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_push_outbox_GameInvitationId",
                schema: "social",
                table: "push_outbox",
                column: "GameInvitationId",
                unique: true,
                filter: "\"GameInvitationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_delivery_outbox_ReferenceId",
                schema: "social",
                table: "delivery_outbox",
                column: "ReferenceId",
                filter: "\"ReferenceId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_push_outbox_GameInvitationId",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropIndex(
                name: "IX_delivery_outbox_ReferenceId",
                schema: "social",
                table: "delivery_outbox");

            migrationBuilder.DropColumn(
                name: "GameInvitationId",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropColumn(
                name: "Account",
                schema: "social",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "GameInvites",
                schema: "social",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "ReferenceId",
                schema: "social",
                table: "delivery_outbox");
        }
    }
}
