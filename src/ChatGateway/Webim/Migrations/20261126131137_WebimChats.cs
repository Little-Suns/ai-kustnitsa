using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatGateway.Webim.Migrations
{
    /// <inheritdoc />
    public partial class WebimChats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "gateway");

            migrationBuilder.CreateTable(
                name: "webim_chats",
                schema: "gateway",
                columns: table => new
                {
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visitor_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    visitor_fields = table.Column<string>(type: "jsonb", nullable: true),
                    channel = table.Column<string>(type: "jsonb", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    last_event_id = table.Column<long>(type: "bigint", nullable: false),
                    greeted = table.Column<bool>(type: "boolean", nullable: false),
                    ticket_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    redirect_pending = table.Column<bool>(type: "boolean", nullable: false),
                    buttons = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_webim_chats", x => x.chat_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_webim_chats_conversation_id",
                schema: "gateway",
                table: "webim_chats",
                column: "conversation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_webim_chats_status_updated_at",
                schema: "gateway",
                table: "webim_chats",
                columns: new[] { "status", "updated_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "webim_chats",
                schema: "gateway");
        }
    }
}
