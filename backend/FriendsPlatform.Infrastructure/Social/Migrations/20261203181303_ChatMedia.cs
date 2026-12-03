using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FriendsPlatform.Infrastructure.Social.Migrations
{
    /// <inheritdoc />
    public partial class ChatMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AttachmentExpiresAt",
                schema: "social",
                table: "messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttachmentKind",
                schema: "social",
                table: "messages",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "chat_attachments",
                schema: "social",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    Payload = table.Column<byte[]>(type: "bytea", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_attachments", x => x.MessageId);
                    table.CheckConstraint("chat_attachment_size", "\"Bytes\" BETWEEN 1 AND 10000000");
                    table.ForeignKey(
                        name: "FK_chat_attachments_messages_MessageId",
                        column: x => x.MessageId,
                        principalSchema: "social",
                        principalTable: "messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chat_upload_reservations",
                schema: "social",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuoteVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Bytes = table.Column<int>(type: "integer", nullable: false),
                    Caption = table.Column<byte[]>(type: "bytea", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chat_upload_reservations", x => x.Id);
                    table.CheckConstraint("chat_upload_size", "\"Bytes\" BETWEEN 1 AND 10000000");
                    table.ForeignKey(
                        name: "FK_chat_upload_reservations_conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalSchema: "social",
                        principalTable: "conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_chat_attachments_ExpiresAt",
                schema: "social",
                table: "chat_attachments",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_chat_attachments_OwnerId",
                schema: "social",
                table: "chat_attachments",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_chat_upload_reservations_ConversationId_OwnerId_OperationId",
                schema: "social",
                table: "chat_upload_reservations",
                columns: new[] { "ConversationId", "OwnerId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_chat_upload_reservations_ExpiresAt",
                schema: "social",
                table: "chat_upload_reservations",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_chat_upload_reservations_OwnerId",
                schema: "social",
                table: "chat_upload_reservations",
                column: "OwnerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chat_attachments",
                schema: "social");

            migrationBuilder.DropTable(
                name: "chat_upload_reservations",
                schema: "social");

            migrationBuilder.DropColumn(
                name: "AttachmentExpiresAt",
                schema: "social",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "AttachmentKind",
                schema: "social",
                table: "messages");
        }
    }
}
