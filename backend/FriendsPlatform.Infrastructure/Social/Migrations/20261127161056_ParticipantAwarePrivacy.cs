using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class ParticipantAwarePrivacy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "privacy_erasure_requests",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_privacy_erasure_requests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "privacy_audit",
                schema: "social",
                columns: table => new
                {
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<byte[]>(type: "bytea", nullable: false),
                    PreviousHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_privacy_audit", x => new { x.RequestId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_privacy_audit_privacy_erasure_requests_RequestId",
                        column: x => x.RequestId,
                        principalSchema: "social",
                        principalTable: "privacy_erasure_requests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                CREATE FUNCTION social.prevent_privacy_audit_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Privacy audit is append-only';
                END;
                $$;
                CREATE TRIGGER privacy_audit_append_only
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON social.privacy_audit
                    FOR EACH STATEMENT EXECUTE FUNCTION social.prevent_privacy_audit_change();
                """);

            migrationBuilder.CreateIndex(
                name: "IX_messages_SenderId_CreatedAt_Id",
                schema: "social",
                table: "messages",
                columns: new[] { "SenderId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_privacy_erasure_requests_CreatedAt_Id",
                schema: "social",
                table: "privacy_erasure_requests",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_privacy_erasure_requests_UserId",
                schema: "social",
                table: "privacy_erasure_requests",
                column: "UserId",
                unique: true,
                filter: "\"Status\" IN ('pending','held')");

            migrationBuilder.CreateIndex(
                name: "IX_privacy_erasure_requests_UserId_CreatedAt",
                schema: "social",
                table: "privacy_erasure_requests",
                columns: new[] { "UserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER privacy_audit_append_only ON social.privacy_audit;
                DROP FUNCTION social.prevent_privacy_audit_change();
                """);

            migrationBuilder.DropTable(
                name: "privacy_audit",
                schema: "social");

            migrationBuilder.DropTable(
                name: "privacy_erasure_requests",
                schema: "social");

            migrationBuilder.DropIndex(
                name: "IX_messages_SenderId_CreatedAt_Id",
                schema: "social",
                table: "messages");
        }
    }
}
