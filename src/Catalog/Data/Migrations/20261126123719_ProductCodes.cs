using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Catalog.Data.Migrations
{
    /// <summary>
    /// T-512: vendor article codes of the variants (taken from offer URLs) indexed in search_fts as simple tokens.
    /// A stored generated column cannot change its expression in place, so search_fts and its GIN index are recreated.
    /// Existing cards get codes on the next rebuild (feed import or POST /admin/rebuild-groups).
    /// </summary>
    public partial class ProductCodes : Migration
    {
        private const string FtsWithCodes =
            "setweight(to_tsvector('russian'::regconfig, name || ' ' || coalesce(vendor, '')), 'A') || " +
            "setweight(to_tsvector('simple'::regconfig, name || ' ' || coalesce(vendor, '')), 'A') || " +
            "setweight(to_tsvector('russian'::regconfig, name_terms), 'B') || " +
            "setweight(to_tsvector('simple'::regconfig, name_terms), 'B') || " +
            "setweight(to_tsvector('simple'::regconfig, codes), 'B') || " +
            "setweight(to_tsvector('russian'::regconfig, search_text), 'C') || " +
            "setweight(to_tsvector('simple'::regconfig, search_text), 'D')";

        private const string FtsWithoutCodes =
            "setweight(to_tsvector('russian'::regconfig, name || ' ' || coalesce(vendor, '')), 'A') || " +
            "setweight(to_tsvector('simple'::regconfig, name || ' ' || coalesce(vendor, '')), 'A') || " +
            "setweight(to_tsvector('russian'::regconfig, name_terms), 'B') || " +
            "setweight(to_tsvector('simple'::regconfig, name_terms), 'B') || " +
            "setweight(to_tsvector('russian'::regconfig, search_text), 'C') || " +
            "setweight(to_tsvector('simple'::regconfig, search_text), 'D')";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "codes",
                schema: "catalog",
                table: "product_groups",
                type: "text",
                nullable: false,
                defaultValue: "");

            RecreateSearchFts(migrationBuilder, FtsWithCodes);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            RecreateSearchFts(migrationBuilder, FtsWithoutCodes);

            migrationBuilder.DropColumn(
                name: "codes",
                schema: "catalog",
                table: "product_groups");
        }

        private static void RecreateSearchFts(MigrationBuilder migrationBuilder, string expression)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS catalog.\"IX_product_groups_search_fts\"");
            migrationBuilder.Sql("ALTER TABLE catalog.product_groups DROP COLUMN search_fts");
            migrationBuilder.Sql($"ALTER TABLE catalog.product_groups ADD COLUMN search_fts tsvector NOT NULL GENERATED ALWAYS AS ({expression}) STORED");
            migrationBuilder.Sql("CREATE INDEX \"IX_product_groups_search_fts\" ON catalog.product_groups USING GIN (search_fts)");
        }
    }
}
