using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class ConsentedPresenceHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "presence_days",
                schema: "social",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Connected = table.Column<NpgsqlRange<DateTime>[]>(type: "tstzmultirange", nullable: false),
                    Active = table.Column<NpgsqlRange<DateTime>[]>(type: "tstzmultirange", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_presence_days", x => new { x.UserId, x.Day });
                });

            migrationBuilder.CreateTable(
                name: "presence_months",
                schema: "social",
                columns: table => new
                {
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    ConnectedSeconds = table.Column<long>(type: "bigint", nullable: false),
                    ActiveSeconds = table.Column<long>(type: "bigint", nullable: false),
                    SampledAccountDays = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_presence_months", x => x.Month);
                });

            migrationBuilder.CreateIndex(
                name: "IX_presence_days_Day",
                schema: "social",
                table: "presence_days",
                column: "Day");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "presence_days",
                schema: "social");

            migrationBuilder.DropTable(
                name: "presence_months",
                schema: "social");
        }
    }
}
