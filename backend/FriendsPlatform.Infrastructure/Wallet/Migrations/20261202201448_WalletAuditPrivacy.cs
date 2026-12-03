using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Wallet.Migrations
{
    /// <inheritdoc />
    public partial class WalletAuditPrivacy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AfterUnlimited",
                schema: "wallet",
                table: "wallet_ledger",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BeforeUnlimited",
                schema: "wallet",
                table: "wallet_ledger",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CreatedAt",
                schema: "wallet",
                table: "pricing_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                CREATE TRIGGER wallet_prices_are_append_only
                    BEFORE UPDATE OR DELETE ON wallet.pricing_versions
                    FOR EACH ROW EXECUTE FUNCTION wallet.reject_ledger_change();

                CREATE FUNCTION wallet.erase_owner_state() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    balance_before bigint;
                    unlimited_before boolean;
                BEGIN
                    IF NEW."Mode" <> 'main' OR NEW."Status" <> 'erased' OR OLD."Status" = 'erased' THEN
                        RETURN NEW;
                    END IF;

                    SELECT "Balance", "Unlimited" INTO balance_before, unlimited_before
                    FROM wallet.wallets WHERE "AccountId" = NEW."Id" FOR UPDATE;
                    IF FOUND THEN
                        IF balance_before > 0 OR unlimited_before THEN
                            INSERT INTO wallet.wallet_ledger ("Id", "AccountId", "OperationId", "Kind",
                                "Delta", "BeforeBalance", "AfterBalance", "CreatedAt", "BeforeUnlimited", "AfterUnlimited")
                            VALUES (gen_random_uuid(), NEW."Id", NEW."Id", 'account-erasure',
                                -balance_before, balance_before, 0, CURRENT_TIMESTAMP, unlimited_before, FALSE);
                        END IF;
                        UPDATE wallet.wallets SET "Balance" = 0, "Unlimited" = FALSE WHERE "AccountId" = NEW."Id";
                    END IF;

                    DELETE FROM wallet.daily_login_activity WHERE "AccountId" = NEW."Id";
                    DELETE FROM wallet.daily_reward_claims WHERE "AccountId" = NEW."Id";
                    DELETE FROM wallet.free_message_usage WHERE "AccountId" = NEW."Id";
                    DELETE FROM wallet.message_price_units AS units USING social.messages AS message
                    WHERE units."MessageId" = message."Id" AND message."SenderId" = NEW."Id";
                    UPDATE wallet.coin_requests SET "State" = 'canceled', "ResolvedAt" = CURRENT_TIMESTAMP
                    WHERE "State" = 'pending' AND (NEW."Id" IN ("RequesterId", "PayerId"));
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER wallet_remove_erased_owner_state
                    AFTER UPDATE OF "Status" ON public.users
                    FOR EACH ROW EXECUTE FUNCTION wallet.erase_owner_state();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER wallet_remove_erased_owner_state ON public.users;
                DROP FUNCTION wallet.erase_owner_state();
                DROP TRIGGER wallet_prices_are_append_only ON wallet.pricing_versions;
                """);
            migrationBuilder.DropColumn(
                name: "AfterUnlimited",
                schema: "wallet",
                table: "wallet_ledger");

            migrationBuilder.DropColumn(
                name: "BeforeUnlimited",
                schema: "wallet",
                table: "wallet_ledger");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                schema: "wallet",
                table: "pricing_versions");
        }
    }
}
