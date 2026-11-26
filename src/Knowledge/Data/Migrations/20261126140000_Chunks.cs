using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Data.Migrations
{
    /// <summary>
    /// knowledge.chunks: fragments of knowledge base pages with a generated tsvector (russian + simple).
    /// The table is not mapped in EF: it is accessed with plain SQL. The <c>embedding vector(N)</c> column and its HNSW
    /// index are created at runtime by <see cref="Knowledge.Indexing.ChunkStore"/>, because N comes from
    /// <c>Llm:EmbeddingDimensions</c> and may differ between stands.
    /// </summary>
    [DbContext(typeof(KnowledgeDbContext))]
    [Migration("20261126140000_Chunks")]
    public partial class Chunks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE knowledge.chunks (
                    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    url text NOT NULL,
                    ordinal integer NOT NULL,
                    title text NOT NULL,
                    heading_path text NOT NULL,
                    text text NOT NULL,
                    content_hash text NOT NULL,
                    updated_at timestamptz NOT NULL DEFAULT now(),
                    tsv tsvector GENERATED ALWAYS AS (
                        setweight(to_tsvector('russian'::regconfig, title || ' ' || heading_path), 'A')
                        || setweight(to_tsvector('russian'::regconfig, text), 'B')
                        || setweight(to_tsvector('simple'::regconfig, title || ' ' || heading_path || ' ' || text), 'D')
                    ) STORED,
                    CONSTRAINT ux_chunks_url_ordinal UNIQUE (url, ordinal)
                );
                CREATE INDEX ix_chunks_tsv ON knowledge.chunks USING gin (tsv);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS knowledge.chunks;");
        }
    }
}
