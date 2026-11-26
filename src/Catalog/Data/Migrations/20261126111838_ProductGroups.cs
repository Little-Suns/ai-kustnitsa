using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Catalog.Data.Migrations
{
    /// <inheritdoc />
    public partial class ProductGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "product_groups",
                schema: "catalog",
                columns: table => new
                {
                    key = table.Column<string>(type: "text", nullable: false),
                    group_id = table.Column<long>(type: "bigint", nullable: true),
                    name = table.Column<string>(type: "text", nullable: false),
                    vendor = table.Column<string>(type: "text", nullable: true),
                    category_id = table.Column<long>(type: "bigint", nullable: true),
                    category_ids = table.Column<long[]>(type: "bigint[]", nullable: false),
                    category_path = table.Column<string>(type: "text", nullable: true),
                    description = table.Column<string>(type: "text", nullable: true),
                    offer_ids = table.Column<long[]>(type: "bigint[]", nullable: false),
                    offer_count = table.Column<int>(type: "integer", nullable: false),
                    available_count = table.Column<int>(type: "integer", nullable: false),
                    available = table.Column<bool>(type: "boolean", nullable: false),
                    price_min = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    price_max = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    in_ru_registry = table.Column<bool>(type: "boolean", nullable: false),
                    product_type = table.Column<string>(type: "text", nullable: true),
                    org_types = table.Column<string[]>(type: "text[]", nullable: false),
                    varying_params = table.Column<string>(type: "jsonb", nullable: false),
                    common_params = table.Column<string>(type: "jsonb", nullable: false),
                    url = table.Column<string>(type: "text", nullable: true),
                    picture = table.Column<string>(type: "text", nullable: true),
                    search_text = table.Column<string>(type: "text", nullable: false),
                    search_vector = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: false)
                        .Annotation("Npgsql:TsVectorConfig", "russian")
                        .Annotation("Npgsql:TsVectorProperties", new[] { "search_text" })
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_groups", x => x.key);
                });

            migrationBuilder.CreateIndex(
                name: "IX_product_groups_category_ids",
                schema: "catalog",
                table: "product_groups",
                column: "category_ids")
                .Annotation("Npgsql:IndexMethod", "GIN");

            migrationBuilder.CreateIndex(
                name: "IX_product_groups_group_id",
                schema: "catalog",
                table: "product_groups",
                column: "group_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_groups_search_vector",
                schema: "catalog",
                table: "product_groups",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "GIN");

            migrationBuilder.CreateIndex(
                name: "IX_product_groups_vendor",
                schema: "catalog",
                table: "product_groups",
                column: "vendor");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "product_groups",
                schema: "catalog");
        }
    }
}
