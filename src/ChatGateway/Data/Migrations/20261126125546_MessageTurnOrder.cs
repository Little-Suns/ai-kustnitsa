using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatGateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class MessageTurnOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "turn_event_id",
                schema: "gateway",
                table: "messages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // Existing rows: an assistant message takes the event_id of the user message it answers (turn_id),
            // everything else (user, manager, an answer without its question) opens its own turn.
            migrationBuilder.Sql("""
                UPDATE gateway.messages m
                SET turn_event_id = COALESCE(
                    (SELECT q.event_id FROM gateway.messages q
                     WHERE q.id = m.turn_id AND q.conversation_id = m.conversation_id AND q.id <> m.id),
                    m.event_id);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_messages_conversation_id_turn_event_id_event_id",
                schema: "gateway",
                table: "messages",
                columns: new[] { "conversation_id", "turn_event_id", "event_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_messages_conversation_id_turn_event_id_event_id",
                schema: "gateway",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "turn_event_id",
                schema: "gateway",
                table: "messages");
        }
    }
}
