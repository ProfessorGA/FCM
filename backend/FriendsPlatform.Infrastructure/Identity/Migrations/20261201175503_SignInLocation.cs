using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Identity.Migrations
{
    /// <inheritdoc />
    public partial class SignInLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SignInLocationCiphertext",
                table: "sessions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SignInLocationCiphertext",
                table: "sessions");
        }
    }
}
