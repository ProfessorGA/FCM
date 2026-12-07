using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FriendsPlatform.Infrastructure.Wallet.Migrations;

[DbContext(typeof(WalletDbContext))]
[Migration("20261207090000_PendingMemberWallets")]
public sealed class PendingMemberWallets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(ProvisionOwners(allowPending: true));
        migrationBuilder.Sql("""
            INSERT INTO wallet.wallets ("AccountId", "Balance", "Unlimited")
            SELECT "Id", 0, FALSE FROM public.users WHERE "Mode" = 'main' AND "Status" = 'pending'
            ON CONFLICT ("AccountId") DO NOTHING;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(ProvisionOwners(allowPending: false));

    private static string ProvisionOwners(bool allowPending) => $$"""
        CREATE OR REPLACE FUNCTION wallet.provision_approved_owner() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW."Mode" <> 'main' OR NEW."Status" NOT IN ('approved'{{(allowPending ? ", 'pending'" : "")}}) THEN
                RETURN NEW;
            END IF;

            INSERT INTO wallet.wallets ("AccountId", "Balance", "Unlimited")
            VALUES (NEW."Id", 0, FALSE) ON CONFLICT ("AccountId") DO NOTHING;

            IF NEW."Status" = 'approved' THEN
                WITH granted AS (
                    UPDATE wallet.wallets AS w SET "Balance" = w."Balance" + 500
                    WHERE w."AccountId" = NEW."Id" AND NOT EXISTS (
                        SELECT 1 FROM wallet.wallet_ledger AS entry WHERE entry."AccountId" = NEW."Id"
                            AND entry."OperationId" = NEW."Id" AND entry."Kind" = 'joining-bonus'
                    )
                    RETURNING w."AccountId", w."Balance", w."Unlimited"
                )
                INSERT INTO wallet.wallet_ledger ("Id", "AccountId", "OperationId", "Kind", "Delta",
                    "BeforeBalance", "AfterBalance", "CreatedAt", "BeforeUnlimited", "AfterUnlimited")
                SELECT gen_random_uuid(), "AccountId", "AccountId", 'joining-bonus', 500,
                    "Balance" - 500, "Balance", CURRENT_TIMESTAMP, "Unlimited", "Unlimited" FROM granted;
            END IF;
            RETURN NEW;
        END;
        $$;
        """;
}
