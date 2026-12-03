using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class PushDeliveryOutcomes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClientConfirmedAt",
                schema: "social",
                table: "push_outbox",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ConfirmationHash",
                schema: "social",
                table: "push_outbox",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                schema: "social",
                table: "push_outbox",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProviderAcceptedAt",
                schema: "social",
                table: "push_outbox",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClientConfirmedAt",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropColumn(
                name: "ConfirmationHash",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropColumn(
                name: "Outcome",
                schema: "social",
                table: "push_outbox");

            migrationBuilder.DropColumn(
                name: "ProviderAcceptedAt",
                schema: "social",
                table: "push_outbox");
        }
    }
}
