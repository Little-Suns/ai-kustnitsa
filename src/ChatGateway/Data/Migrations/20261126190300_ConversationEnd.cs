using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatGateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class ConversationEnd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "end_reason",
                schema: "gateway",
                table: "conversations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ended_at",
                schema: "gateway",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_conversations_ended_at",
                schema: "gateway",
                table: "conversations",
                column: "ended_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_conversations_ended_at",
                schema: "gateway",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "end_reason",
                schema: "gateway",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "ended_at",
                schema: "gateway",
                table: "conversations");
        }
    }
}
