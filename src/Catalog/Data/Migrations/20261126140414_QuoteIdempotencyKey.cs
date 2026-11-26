using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Catalog.Data.Migrations
{
    /// <inheritdoc />
    public partial class QuoteIdempotencyKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                schema: "catalog",
                table: "quotes",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotes_idempotency_key",
                schema: "catalog",
                table: "quotes",
                column: "idempotency_key",
                unique: true,
                filter: "idempotency_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_quotes_idempotency_key",
                schema: "catalog",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                schema: "catalog",
                table: "quotes");
        }
    }
}
