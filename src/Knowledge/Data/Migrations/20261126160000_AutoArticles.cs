using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Data.Migrations
{
    /// <summary>
    /// Articles learned from resolved dialogs (T-509, see docs/knowledge-learning.md):
    /// <list type="bullet">
    /// <item><c>knowledge.chunks.source</c>: <c>site</c> (the crawl snapshot) or <c>auto</c>. Re-indexing the snapshot
    /// touches only <c>site</c> rows, so learned articles survive it.</item>
    /// <item><c>knowledge.auto_articles</c>: question/answer pairs with a link to the dialog; an active article has one
    /// chunk (url <c>kb://auto/{id}</c>), a hidden one has none.</item>
    /// <item><c>knowledge.review_queue</c>: answers that contradict the base, waiting for the manager's decision.</item>
    /// <item><c>knowledge.learn_log</c>: one row per processed ticket / dialog — the idempotency key of the learner.</item>
    /// </list>
    /// </summary>
    [DbContext(typeof(KnowledgeDbContext))]
    [Migration("20261126160000_AutoArticles")]
    public partial class AutoArticles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE knowledge.chunks ADD COLUMN source text NOT NULL DEFAULT 'site';
                CREATE INDEX ix_chunks_source ON knowledge.chunks (source);

                CREATE TABLE knowledge.auto_articles (
                    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    question text NOT NULL,
                    answer text NOT NULL,
                    status text NOT NULL DEFAULT 'active',
                    source_kind text NOT NULL,
                    source_ref text NOT NULL,
                    conversation_id uuid,
                    sources jsonb NOT NULL DEFAULT '[]',
                    merged_count integer NOT NULL DEFAULT 1,
                    created_at timestamptz NOT NULL DEFAULT now(),
                    updated_at timestamptz NOT NULL DEFAULT now(),
                    hidden_at timestamptz,
                    hidden_by text
                );
                CREATE INDEX ix_auto_articles_status ON knowledge.auto_articles (status, updated_at DESC);

                CREATE TABLE knowledge.review_queue (
                    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    question text NOT NULL,
                    answer text NOT NULL,
                    source_kind text NOT NULL,
                    source_ref text NOT NULL,
                    conversation_id uuid,
                    conflict_url text NOT NULL,
                    conflict_title text NOT NULL,
                    conflict_text text NOT NULL,
                    reason text NOT NULL DEFAULT '',
                    status text NOT NULL DEFAULT 'pending',
                    article_id bigint,
                    created_at timestamptz NOT NULL DEFAULT now(),
                    resolved_at timestamptz,
                    resolved_by text
                );
                CREATE INDEX ix_review_queue_status ON knowledge.review_queue (status, created_at DESC);

                CREATE TABLE knowledge.learn_log (
                    source_key text PRIMARY KEY,
                    status text NOT NULL,
                    detail text NOT NULL DEFAULT '',
                    attempts integer NOT NULL DEFAULT 1,
                    processed_at timestamptz NOT NULL DEFAULT now()
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM knowledge.chunks WHERE source <> 'site';
                DROP TABLE IF EXISTS knowledge.learn_log;
                DROP TABLE IF EXISTS knowledge.review_queue;
                DROP TABLE IF EXISTS knowledge.auto_articles;
                DROP INDEX IF EXISTS knowledge.ix_chunks_source;
                ALTER TABLE knowledge.chunks DROP COLUMN IF EXISTS source;
                """);
        }
    }
}
