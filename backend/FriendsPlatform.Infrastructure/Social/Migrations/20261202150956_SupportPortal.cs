using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class SupportPortal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Support",
                schema: "social",
                table: "notification_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "support_threads",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClientOperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<byte[]>(type: "bytea", nullable: false),
                    Category = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Priority = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FirstResponseAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StaffUpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OwnerViewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FeedbackRating = table.Column<int>(type: "integer", nullable: true),
                    FeedbackComment = table.Column<byte[]>(type: "bytea", nullable: true),
                    FeedbackAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_threads", x => x.Id);
                    table.CheckConstraint("CK_support_threads_feedback_rating", "\"FeedbackRating\" BETWEEN 1 AND 5");
                    table.CheckConstraint("CK_support_threads_status", "\"Status\" IN ('open', 'waiting-for-user', 'resolved')");
                });

            migrationBuilder.CreateTable(
                name: "support_messages",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClientOperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStaff = table.Column<bool>(type: "boolean", nullable: false),
                    Body = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_messages_support_threads_TicketId",
                        column: x => x.TicketId,
                        principalSchema: "social",
                        principalTable: "support_threads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_support_messages_TicketId_AuthorId_ClientOperationId",
                schema: "social",
                table: "support_messages",
                columns: new[] { "TicketId", "AuthorId", "ClientOperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_messages_TicketId_CreatedAt_Id",
                schema: "social",
                table: "support_messages",
                columns: new[] { "TicketId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_support_threads_CreatedAt",
                schema: "social",
                table: "support_threads",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_support_threads_OwnerId_ClientOperationId",
                schema: "social",
                table: "support_threads",
                columns: new[] { "OwnerId", "ClientOperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_support_threads_OwnerId_CreatedAt",
                schema: "social",
                table: "support_threads",
                columns: new[] { "OwnerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_support_threads_OwnerId_UpdatedAt_Id",
                schema: "social",
                table: "support_threads",
                columns: new[] { "OwnerId", "UpdatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_support_threads_Status_UpdatedAt_Id",
                schema: "social",
                table: "support_threads",
                columns: new[] { "Status", "UpdatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_support_threads_UpdatedAt_Id",
                schema: "social",
                table: "support_threads",
                columns: new[] { "UpdatedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "support_messages",
                schema: "social");

            migrationBuilder.DropTable(
                name: "support_threads",
                schema: "social");

            migrationBuilder.DropColumn(
                name: "Support",
                schema: "social",
                table: "notification_preferences");
        }
    }
}
