using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Identity.Migrations
{
    /// <inheritdoc />
    public partial class TrustedMobileAndLocationConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ShareSignInLocation",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SignInLocationConsentAt",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PersistentFamilyId",
                table: "sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "identity_refresh_tokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FamilyId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "text", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConsumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_refresh_tokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_identity_refresh_tokens_trusted_devices_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "trusted_devices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_identity_refresh_tokens_users_AccountId",
                        column: x => x.AccountId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sessions_PersistentFamilyId",
                table: "sessions",
                column: "PersistentFamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_refresh_tokens_AccountId",
                table: "identity_refresh_tokens",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_refresh_tokens_DeviceId_ExpiresAt",
                table: "identity_refresh_tokens",
                columns: new[] { "DeviceId", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_identity_refresh_tokens_FamilyId",
                table: "identity_refresh_tokens",
                column: "FamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_refresh_tokens_TokenHash",
                table: "identity_refresh_tokens",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "identity_refresh_tokens");

            migrationBuilder.DropIndex(
                name: "IX_sessions_PersistentFamilyId",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "ShareSignInLocation",
                table: "users");

            migrationBuilder.DropColumn(
                name: "SignInLocationConsentAt",
                table: "users");

            migrationBuilder.DropColumn(
                name: "PersistentFamilyId",
                table: "sessions");
        }
    }
}
