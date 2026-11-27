using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FriendsPlatform.Infrastructure.Games.Migrations
{
    /// <inheritdoc />
    public partial class InitialGames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "games");

            migrationBuilder.CreateTable(
                name: "game_definitions",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    Title = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    MinPlayers = table.Column<int>(type: "integer", nullable: false),
                    MaxPlayers = table.Column<int>(type: "integer", nullable: false),
                    SupportsSolo = table.Column<bool>(type: "boolean", nullable: false),
                    Rules = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_definitions", x => x.Id);
                    table.UniqueConstraint("AK_game_definitions_Slug", x => x.Slug);
                });

            migrationBuilder.CreateTable(
                name: "game_moderation_actions",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    AdminCredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    AdminSessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_moderation_actions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "game_rooms",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    GameId = table.Column<string>(type: "character varying(36)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    HostSlot = table.Column<int>(type: "integer", nullable: false),
                    Solo = table.Column<bool>(type: "boolean", nullable: false),
                    TurnSeconds = table.Column<int>(type: "integer", nullable: false),
                    GraceSeconds = table.Column<int>(type: "integer", nullable: false),
                    LobbyMinutes = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_rooms", x => x.Id);
                    table.ForeignKey(
                        name: "FK_game_rooms_game_definitions_GameId",
                        column: x => x.GameId,
                        principalSchema: "games",
                        principalTable: "game_definitions",
                        principalColumn: "Slug",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "game_invitations",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromCredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToCredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromNickname = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_invitations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_game_invitations_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "game_moves",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorCredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Action = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: true),
                    Text = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_moves", x => x.Id);
                    table.ForeignKey(
                        name: "FK_game_moves_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "game_participants",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    CredentialId = table.Column<Guid>(type: "uuid", nullable: true),
                    Nickname = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Ready = table.Column<bool>(type: "boolean", nullable: false),
                    Forfeited = table.Column<bool>(type: "boolean", nullable: false),
                    MissedTurns = table.Column<int>(type: "integer", nullable: false),
                    LastMissedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_participants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_game_participants_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "game_results",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    WinnerSlots = table.Column<int[]>(type: "integer[]", nullable: false),
                    Scores = table.Column<int[]>(type: "integer[]", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_results", x => x.Id);
                    table.ForeignKey(
                        name: "FK_game_results_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "game_snapshots",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_game_snapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_game_snapshots_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "resume_tickets",
                schema: "games",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoomId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParticipantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    IssuerCredentialId = table.Column<Guid>(type: "uuid", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConsumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resume_tickets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_resume_tickets_game_participants_ParticipantId",
                        column: x => x.ParticipantId,
                        principalSchema: "games",
                        principalTable: "game_participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_resume_tickets_game_rooms_RoomId",
                        column: x => x.RoomId,
                        principalSchema: "games",
                        principalTable: "game_rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                schema: "games",
                table: "game_definitions",
                columns: new[] { "Id", "MaxPlayers", "MinPlayers", "Rules", "Slug", "SupportsSolo", "Title" },
                values: new object[,]
                {
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000001"), 2, 2, "Take turns placing a mark. Line up three marks horizontally, vertically or diagonally to win.", "tic-tac-toe", true, "Tic-Tac-Toe" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000002"), 2, 2, "Drop a piece into a column. The first player to connect four horizontally, vertically or diagonally wins.", "connect-four", true, "Connect Four" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000003"), 4, 2, "Flip two cards. A match earns a point and another turn. Find the most of the eight pairs to win.", "memory-match", true, "Memory Match" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000004"), 4, 2, "Everyone gets three general-knowledge questions. Earn one point per correct answer. The highest score wins.", "friends-quiz", true, "Friends Quiz" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000005"), 4, 2, "Guess the five-letter answer. You get six guesses each. Colors show exact and misplaced letters. The first correct guess wins.", "word-puzzle", true, "Word Puzzle" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000006"), 4, 2, "Roll to move, climb ladders and slide down snakes. Land exactly on square 100 to win.", "snakes-and-ladders", true, "Snakes and Ladders" },
                    { new Guid("537fc273-6c17-4f6d-8ca7-000000000007"), 4, 2, "Roll six to leave home. A six gives another turn. Capture on unprotected shared squares. Bring all four tokens home on exact rolls to win.", "ludo", true, "Ludo" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_game_invitations_RoomId_ToCredentialId_Status",
                schema: "games",
                table: "game_invitations",
                columns: new[] { "RoomId", "ToCredentialId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_game_invitations_ToCredentialId_Status_ExpiresAt",
                schema: "games",
                table: "game_invitations",
                columns: new[] { "ToCredentialId", "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_game_moderation_actions_RoomId_CreatedAt",
                schema: "games",
                table: "game_moderation_actions",
                columns: new[] { "RoomId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_game_moves_RoomId_OperationId",
                schema: "games",
                table: "game_moves",
                columns: new[] { "RoomId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_moves_RoomId_Version",
                schema: "games",
                table: "game_moves",
                columns: new[] { "RoomId", "Version" });

            migrationBuilder.CreateIndex(
                name: "IX_game_participants_CredentialId",
                schema: "games",
                table: "game_participants",
                column: "CredentialId");

            migrationBuilder.CreateIndex(
                name: "IX_game_participants_RoomId_OwnerId",
                schema: "games",
                table: "game_participants",
                columns: new[] { "RoomId", "OwnerId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_participants_RoomId_Slot",
                schema: "games",
                table: "game_participants",
                columns: new[] { "RoomId", "Slot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_results_RoomId",
                schema: "games",
                table: "game_results",
                column: "RoomId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_rooms_Code",
                schema: "games",
                table: "game_rooms",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_game_rooms_GameId",
                schema: "games",
                table: "game_rooms",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_game_rooms_Status_Deadline",
                schema: "games",
                table: "game_rooms",
                columns: new[] { "Status", "Deadline" });

            migrationBuilder.CreateIndex(
                name: "IX_game_rooms_UpdatedAt_Id",
                schema: "games",
                table: "game_rooms",
                columns: new[] { "UpdatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_game_snapshots_RoomId",
                schema: "games",
                table: "game_snapshots",
                column: "RoomId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resume_tickets_Digest",
                schema: "games",
                table: "resume_tickets",
                column: "Digest",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resume_tickets_ExpiresAt",
                schema: "games",
                table: "resume_tickets",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_resume_tickets_ParticipantId",
                schema: "games",
                table: "resume_tickets",
                column: "ParticipantId");

            migrationBuilder.CreateIndex(
                name: "IX_resume_tickets_RoomId",
                schema: "games",
                table: "resume_tickets",
                column: "RoomId");

            migrationBuilder.Sql("""
                CREATE FUNCTION games.prevent_moderation_history_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Game moderation history is append-only';
                END;
                $$;
                CREATE TRIGGER game_moderation_history_append_only
                    BEFORE UPDATE OR DELETE OR TRUNCATE ON games.game_moderation_actions
                    FOR EACH STATEMENT EXECUTE FUNCTION games.prevent_moderation_history_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER game_moderation_history_append_only ON games.game_moderation_actions; DROP FUNCTION games.prevent_moderation_history_change();");

            migrationBuilder.DropTable(
                name: "game_invitations",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_moderation_actions",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_moves",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_results",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_snapshots",
                schema: "games");

            migrationBuilder.DropTable(
                name: "resume_tickets",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_participants",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_rooms",
                schema: "games");

            migrationBuilder.DropTable(
                name: "game_definitions",
                schema: "games");
        }
    }
}
