using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Identity.Migrations
{
    /// <inheritdoc />
    public partial class MemberPasswordRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "identity_password_recovery_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Username = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AccessHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TemporaryHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TemporaryExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_password_recovery_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_identity_password_recovery_requests_users_AccountId",
                        column: x => x.AccountId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "identity_password_recovery_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromAdmin = table.Column<bool>(type: "boolean", nullable: false),
                    BodyCiphertext = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_password_recovery_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_identity_password_recovery_messages_identity_password_recov~",
                        column: x => x.RequestId,
                        principalTable: "identity_password_recovery_requests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_identity_password_recovery_messages_RequestId_CreatedAt_Id",
                table: "identity_password_recovery_messages",
                columns: new[] { "RequestId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_identity_password_recovery_requests_AccessHash",
                table: "identity_password_recovery_requests",
                column: "AccessHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_password_recovery_requests_AccountId",
                table: "identity_password_recovery_requests",
                column: "AccountId",
                unique: true,
                filter: "\"TemporaryHash\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_identity_password_recovery_requests_CreatedAt",
                table: "identity_password_recovery_requests",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_identity_password_recovery_requests_TemporaryHash",
                table: "identity_password_recovery_requests",
                column: "TemporaryHash",
                unique: true,
                filter: "\"TemporaryHash\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_identity_password_recovery_requests_UpdatedAt_Id",
                table: "identity_password_recovery_requests",
                columns: new[] { "UpdatedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "identity_password_recovery_messages");

            migrationBuilder.DropTable(
                name: "identity_password_recovery_requests");
        }
    }
}
