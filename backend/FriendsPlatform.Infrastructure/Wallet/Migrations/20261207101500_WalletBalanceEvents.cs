using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FriendsPlatform.Infrastructure.Wallet.Migrations;

[DbContext(typeof(WalletDbContext))]
[Migration("20261207101500_WalletBalanceEvents")]
public sealed class WalletBalanceEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION wallet.queue_balance_change() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW."BeforeBalance" <> NEW."AfterBalance"
                OR NEW."BeforeUnlimited" IS DISTINCT FROM NEW."AfterUnlimited" THEN
                INSERT INTO social.delivery_outbox ("UserId", "Kind", "CreatedAt", "NextAttemptAt", "Attempts")
                VALUES (NEW."AccountId", 'WalletChanged', clock_timestamp(), clock_timestamp(), 0);
            END IF;
            RETURN NEW;
        END;
        $$;
        CREATE TRIGGER wallet_balance_changed AFTER INSERT ON wallet.wallet_ledger
            FOR EACH ROW EXECUTE FUNCTION wallet.queue_balance_change();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER wallet_balance_changed ON wallet.wallet_ledger;
        DROP FUNCTION wallet.queue_balance_change();
        """);
}
