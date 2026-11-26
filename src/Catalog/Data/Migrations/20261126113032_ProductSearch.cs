using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Catalog.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProductSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "name_terms",
                schema: "catalog",
                table: "product_groups",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "search_fts",
                schema: "catalog",
                table: "product_groups",
                type: "tsvector",
                nullable: false,
                computedColumnSql: "setweight(to_tsvector('russian'::regconfig, name || ' ' || coalesce(vendor, '')), 'A') || setweight(to_tsvector('simple'::regconfig, name || ' ' || coalesce(vendor, '')), 'A') || setweight(to_tsvector('russian'::regconfig, name_terms), 'B') || setweight(to_tsvector('simple'::regconfig, name_terms), 'B') || setweight(to_tsvector('russian'::regconfig, search_text), 'C') || setweight(to_tsvector('simple'::regconfig, search_text), 'D')",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_groups_search_fts",
                schema: "catalog",
                table: "product_groups",
                column: "search_fts")
                .Annotation("Npgsql:IndexMethod", "GIN");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_product_groups_search_fts",
                schema: "catalog",
                table: "product_groups");

            migrationBuilder.DropColumn(
                name: "search_fts",
                schema: "catalog",
                table: "product_groups");

            migrationBuilder.DropColumn(
                name: "name_terms",
                schema: "catalog",
                table: "product_groups");
        }
    }
}
