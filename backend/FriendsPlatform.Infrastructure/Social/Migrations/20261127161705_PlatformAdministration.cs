using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAdministration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArchivedAt",
                schema: "social",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "platform_audit",
                schema: "social",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: true),
                    Action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EncryptedDetail = table.Column<byte[]>(type: "bytea", nullable: false),
                    PreviousHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_audit", x => x.Sequence);
                });

            migrationBuilder.Sql("""
                CREATE FUNCTION social.prevent_platform_audit_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Platform audit is append-only';
                END;
                $$;
                CREATE TRIGGER platform_audit_append_only
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON social.platform_audit
                    FOR EACH STATEMENT EXECUTE FUNCTION social.prevent_platform_audit_change();
                """);

            migrationBuilder.CreateTable(
                name: "platform_policy",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    DefaultGroupRetentionHours = table.Column<int>(type: "integer", nullable: true),
                    GuestAnalyticsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_policy", x => x.Id);
                    table.CheckConstraint("CK_platform_policy_singleton", "\"Id\" = 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER platform_audit_append_only ON social.platform_audit;
                DROP FUNCTION social.prevent_platform_audit_change();
                """);

            migrationBuilder.DropTable(
                name: "platform_audit",
                schema: "social");

            migrationBuilder.DropTable(
                name: "platform_policy",
                schema: "social");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                schema: "social",
                table: "conversations");
        }
    }
}
