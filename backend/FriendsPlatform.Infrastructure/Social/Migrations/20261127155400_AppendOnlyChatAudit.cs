using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations;

[DbContext(typeof(SocialDbContext))]
[Migration("20261127155400_AppendOnlyChatAudit")]
public sealed class AppendOnlyChatAudit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE FUNCTION social.prevent_chat_review_audit_change() RETURNS trigger
            LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Chat review audit is append-only';
            END;
            $$;
            CREATE TRIGGER chat_review_audit_append_only
                BEFORE UPDATE OR DELETE OR TRUNCATE ON social.chat_review_audit
                FOR EACH STATEMENT EXECUTE FUNCTION social.prevent_chat_review_audit_change();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TRIGGER chat_review_audit_append_only ON social.chat_review_audit;
            DROP FUNCTION social.prevent_chat_review_audit_change();
            """);
}
