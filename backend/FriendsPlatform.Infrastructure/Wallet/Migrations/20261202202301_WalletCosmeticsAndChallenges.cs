using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FriendsPlatform.Infrastructure.Wallet.Migrations
{
    /// <inheritdoc />
    public partial class WalletCosmeticsAndChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "challenge_attempts",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    ChallengeId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Choice = table.Column<int>(type: "integer", nullable: false),
                    Correct = table.Column<bool>(type: "boolean", nullable: false),
                    Coins = table.Column<int>(type: "integer", nullable: false),
                    Experience = table.Column<int>(type: "integer", nullable: false),
                    AttemptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_challenge_attempts", x => new { x.AccountId, x.Day, x.Number });
                    table.CheckConstraint("challenge_attempts_bounded", "\"Number\" BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_challenge_attempts_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shop_items",
                schema: "wallet",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Coins = table.Column<int>(type: "integer", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shop_items", x => x.Id);
                    table.CheckConstraint("shop_price_positive", "\"Coins\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "xp_events",
                schema: "wallet",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Points = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_xp_events", x => x.Id);
                    table.CheckConstraint("positive_xp_points", "\"Points\" > 0");
                    table.ForeignKey(
                        name: "FK_xp_events_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cosmetic_purchases",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<string>(type: "character varying(32)", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Coins = table.Column<int>(type: "integer", nullable: false),
                    Equipped = table.Column<bool>(type: "boolean", nullable: false),
                    PurchasedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cosmetic_purchases", x => new { x.AccountId, x.ItemId });
                    table.CheckConstraint("purchase_price_positive", "\"Coins\" > 0");
                    table.ForeignKey(
                        name: "FK_cosmetic_purchases_shop_items_ItemId",
                        column: x => x.ItemId,
                        principalSchema: "wallet",
                        principalTable: "shop_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_cosmetic_purchases_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                schema: "wallet",
                table: "shop_items",
                columns: new[] { "Id", "Coins", "Name", "Order" },
                values: new object[,]
                {
                    { "signal", 110, "Signal ring", 3 },
                    { "sunrise", 80, "Sunrise ring", 2 },
                    { "tide", 60, "Tide ring", 1 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_challenge_attempts_AccountId_Day",
                schema: "wallet",
                table: "challenge_attempts",
                columns: new[] { "AccountId", "Day" },
                unique: true,
                filter: "\"Correct\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_challenge_attempts_AccountId_OperationId",
                schema: "wallet",
                table: "challenge_attempts",
                columns: new[] { "AccountId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_cosmetic_purchases_AccountId",
                schema: "wallet",
                table: "cosmetic_purchases",
                column: "AccountId",
                unique: true,
                filter: "\"Equipped\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_cosmetic_purchases_AccountId_OperationId",
                schema: "wallet",
                table: "cosmetic_purchases",
                columns: new[] { "AccountId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_cosmetic_purchases_ItemId",
                schema: "wallet",
                table: "cosmetic_purchases",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_xp_events_AccountId_Day",
                schema: "wallet",
                table: "xp_events",
                columns: new[] { "AccountId", "Day" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE FUNCTION wallet.erase_owner_engagement() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Mode" = 'main' AND NEW."Status" = 'erased' AND OLD."Status" <> 'erased' THEN
                        DELETE FROM wallet.cosmetic_purchases WHERE "AccountId" = NEW."Id";
                        DELETE FROM wallet.challenge_attempts WHERE "AccountId" = NEW."Id";
                        DELETE FROM wallet.xp_events WHERE "AccountId" = NEW."Id";
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER wallet_remove_erased_engagement
                    AFTER UPDATE OF "Status" ON public.users
                    FOR EACH ROW EXECUTE FUNCTION wallet.erase_owner_engagement();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER wallet_remove_erased_engagement ON public.users;
                DROP FUNCTION wallet.erase_owner_engagement();
                """);
            migrationBuilder.DropTable(
                name: "challenge_attempts",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "cosmetic_purchases",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "xp_events",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "shop_items",
                schema: "wallet");
        }
    }
}
