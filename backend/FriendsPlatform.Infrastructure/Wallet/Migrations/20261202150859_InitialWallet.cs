using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Wallet.Migrations
{
    /// <inheritdoc />
    public partial class InitialWallet : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "wallet");

            migrationBuilder.CreateTable(
                name: "coin_requests",
                schema: "wallet",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequesterId = table.Column<Guid>(type: "uuid", nullable: false),
                    PayerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coin_requests", x => x.Id);
                    table.CheckConstraint("request_amount_positive", "\"Amount\" > 0 AND \"RequesterId\" <> \"PayerId\"");
                });

            migrationBuilder.CreateTable(
                name: "coin_transfers",
                schema: "wallet",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecipientId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coin_transfers", x => x.Id);
                    table.CheckConstraint("transfer_amount_positive", "\"Amount\" > 0 AND \"SenderId\" <> \"RecipientId\"");
                });

            migrationBuilder.CreateTable(
                name: "pricing_versions",
                schema: "wallet",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Feature = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Coins = table.Column<int>(type: "integer", nullable: false),
                    EffectiveAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pricing_versions", x => x.Id);
                    table.CheckConstraint("wallet_price_nonnegative", "\"Coins\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "wallets",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Balance = table.Column<long>(type: "bigint", nullable: false),
                    Unlimited = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallets", x => x.AccountId);
                    table.CheckConstraint("wallet_balance_nonnegative", "\"Balance\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "daily_login_activity",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_login_activity", x => new { x.AccountId, x.Day });
                    table.ForeignKey(
                        name: "FK_daily_login_activity_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "daily_reward_claims",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<int>(type: "integer", nullable: false),
                    ClaimedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_reward_claims", x => new { x.AccountId, x.Day });
                    table.ForeignKey(
                        name: "FK_daily_reward_claims_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "wallet_ledger",
                schema: "wallet",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Delta = table.Column<long>(type: "bigint", nullable: false),
                    BeforeBalance = table.Column<long>(type: "bigint", nullable: false),
                    AfterBalance = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_wallet_ledger", x => x.Id);
                    table.ForeignKey(
                        name: "FK_wallet_ledger_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_coin_requests_PayerId_CreatedAt_Id",
                schema: "wallet",
                table: "coin_requests",
                columns: new[] { "PayerId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_coin_requests_RequesterId_CreatedAt_Id",
                schema: "wallet",
                table: "coin_requests",
                columns: new[] { "RequesterId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_coin_requests_RequesterId_OperationId",
                schema: "wallet",
                table: "coin_requests",
                columns: new[] { "RequesterId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_coin_transfers_RequestId",
                schema: "wallet",
                table: "coin_transfers",
                column: "RequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_coin_transfers_SenderId_OperationId",
                schema: "wallet",
                table: "coin_transfers",
                columns: new[] { "SenderId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pricing_versions_Feature_EffectiveAt",
                schema: "wallet",
                table: "pricing_versions",
                columns: new[] { "Feature", "EffectiveAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_wallet_ledger_AccountId_CreatedAt_Id",
                schema: "wallet",
                table: "wallet_ledger",
                columns: new[] { "AccountId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_wallet_ledger_AccountId_OperationId_Kind",
                schema: "wallet",
                table: "wallet_ledger",
                columns: new[] { "AccountId", "OperationId", "Kind" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE wallet.wallet_ledger ADD CONSTRAINT wallet_ledger_balance_chain
                    CHECK ("BeforeBalance" >= 0 AND "AfterBalance" >= 0 AND "AfterBalance" - "BeforeBalance" = "Delta");

                CREATE FUNCTION wallet.reject_ledger_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Wallet ledger entries are immutable';
                END;
                $$;
                CREATE TRIGGER wallet_ledger_is_append_only
                    BEFORE UPDATE OR DELETE ON wallet.wallet_ledger
                    FOR EACH ROW EXECUTE FUNCTION wallet.reject_ledger_change();

                CREATE FUNCTION wallet.provision_approved_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Mode" = 'main' AND NEW."Status" = 'approved' THEN
                        WITH granted AS (
                            INSERT INTO wallet.wallets ("AccountId", "Balance", "Unlimited")
                            VALUES (NEW."Id", 500, FALSE)
                            ON CONFLICT ("AccountId") DO NOTHING
                            RETURNING "AccountId"
                        )
                        INSERT INTO wallet.wallet_ledger ("Id", "AccountId", "OperationId", "Kind",
                            "Delta", "BeforeBalance", "AfterBalance", "CreatedAt")
                        SELECT gen_random_uuid(), "AccountId", "AccountId", 'joining-bonus',
                            500, 0, 500, CURRENT_TIMESTAMP FROM granted;
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER wallet_provision_on_approval
                    AFTER INSERT OR UPDATE OF "Status" ON public.users
                    FOR EACH ROW EXECUTE FUNCTION wallet.provision_approved_owner();

                WITH granted AS (
                    INSERT INTO wallet.wallets ("AccountId", "Balance", "Unlimited")
                    SELECT "Id", 500, FALSE FROM public.users WHERE "Mode" = 'main' AND "Status" = 'approved'
                    ON CONFLICT ("AccountId") DO NOTHING
                    RETURNING "AccountId"
                )
                INSERT INTO wallet.wallet_ledger ("Id", "AccountId", "OperationId", "Kind",
                    "Delta", "BeforeBalance", "AfterBalance", "CreatedAt")
                SELECT gen_random_uuid(), "AccountId", "AccountId", 'joining-bonus',
                    500, 0, 500, CURRENT_TIMESTAMP FROM granted;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER wallet_provision_on_approval ON public.users;
                DROP FUNCTION wallet.provision_approved_owner();
                DROP TRIGGER wallet_ledger_is_append_only ON wallet.wallet_ledger;
                DROP FUNCTION wallet.reject_ledger_change();
                """);
            migrationBuilder.DropTable(
                name: "coin_requests",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "coin_transfers",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "daily_login_activity",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "daily_reward_claims",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "pricing_versions",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "wallet_ledger",
                schema: "wallet");

            migrationBuilder.DropTable(
                name: "wallets",
                schema: "wallet");
        }
    }
}
