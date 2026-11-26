using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatGateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class ManagerSessionRevocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "revoked_manager_sessions",
                schema: "gateway",
                columns: table => new
                {
                    session_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_revoked_manager_sessions", x => x.session_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_revoked_manager_sessions_expires_at",
                schema: "gateway",
                table: "revoked_manager_sessions",
                column: "expires_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "revoked_manager_sessions",
                schema: "gateway");
        }
    }
}
