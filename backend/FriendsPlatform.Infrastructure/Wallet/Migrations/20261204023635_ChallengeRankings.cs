using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Wallet.Migrations
{
    /// <inheritdoc />
    public partial class ChallengeRankings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "challenge_ranking_preferences",
                schema: "wallet",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    JoinedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_challenge_ranking_preferences", x => x.AccountId);
                    table.ForeignKey(
                        name: "FK_challenge_ranking_preferences_wallets_AccountId",
                        column: x => x.AccountId,
                        principalSchema: "wallet",
                        principalTable: "wallets",
                        principalColumn: "AccountId",
                        onDelete: ReferentialAction.Cascade);
                });
            migrationBuilder.Sql("""
                CREATE FUNCTION wallet.erase_challenge_ranking_preference() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    DELETE FROM wallet.challenge_ranking_preferences WHERE "AccountId" = NEW."Id";
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER wallet_remove_erased_challenge_ranking
                    AFTER UPDATE OF "Status" ON public.users
                    FOR EACH ROW WHEN (NEW."Mode" = 'main' AND NEW."Status" = 'erased' AND OLD."Status" <> 'erased')
                    EXECUTE FUNCTION wallet.erase_challenge_ranking_preference();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER wallet_remove_erased_challenge_ranking ON public.users;
                DROP FUNCTION wallet.erase_challenge_ranking_preference();
                """);
            migrationBuilder.DropTable(
                name: "challenge_ranking_preferences",
                schema: "wallet");
        }
    }
}
