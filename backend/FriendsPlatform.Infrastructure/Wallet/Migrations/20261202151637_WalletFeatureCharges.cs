using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Wallet.Migrations
{
    /// <inheritdoc />
    public partial class WalletFeatureCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Reason",
                schema: "wallet",
                table: "pricing_versions",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "free_message_usage",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Used = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_free_message_usage", x => new { x.AccountId, x.Day });
                    table.CheckConstraint("free_message_daily_count", "\"Used\" BETWEEN 0 AND 10");
                    table.ForeignKey(
                        name: "FK_free_message_usage_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "message_price_units",
                schema: "wallet",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    HighestUnits = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_message_price_units", x => x.MessageId);
                    table.CheckConstraint("positive_message_price_units", "\"HighestUnits\" > 0");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "free_message_usage",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "message_price_units",
                schema: "wallet");

            migrationBuilder.DropColumn(
                name: "Reason",
                schema: "wallet",
                table: "pricing_versions");
        }
    }
}
