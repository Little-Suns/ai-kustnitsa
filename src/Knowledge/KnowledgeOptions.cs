namespace Knowledge;

/// <summary>Configuration section <c>Knowledge</c>: snapshot location, indexing and search settings.</summary>
public sealed class KnowledgeOptions
{
    public const string Section = "Knowledge";

    /// <summary>
    /// Directory of the crawl snapshot (<c>index.json</c> + markdown pages). When empty, <c>materials/kb-snapshot</c>
    /// is searched upwards from the current and the application directories.
    /// </summary>
    public string? SnapshotPath { get; set; }

    /// <summary>Index the snapshot in the background at startup when <c>knowledge.chunks</c> is empty.</summary>
    public bool IndexOnStartup { get; set; } = true;

    /// <summary>Target lower bound of a chunk: small neighbouring sections are merged up to it.</summary>
    public int ChunkMinTokens { get; set; } = 500;

    /// <summary>Upper bound of a chunk: longer sections are split by paragraphs.</summary>
    public int ChunkMaxTokens { get; set; } = 800;

    /// <summary>How much of the previous piece is repeated at the start of the next one when a section is split.</summary>
    public int ChunkOverlapTokens { get; set; } = 100;

    /// <summary>Pages with less text than this (markdown characters) are not indexed: navigation hubs, empty stubs.</summary>
    public int MinPageChars { get; set; } = 200;

    /// <summary>Candidates taken from each retriever (full text, vector) before RRF fusion.</summary>
    public int SearchCandidates { get; set; } = 20;

    /// <summary>Default number of fragments returned by search_kb (~2 KB of text each).</summary>
    public int SearchDefaultLimit { get; set; } = 3;

    /// <summary>
    /// Max number of fragments search_kb returns whatever the request says: 5 fragments are ~11 000 characters,
    /// just under the agent's Agent:MaxToolOutputChars (12 000).
    /// </summary>
    public int SearchMaxLimit { get; set; } = 5;

    /// <summary>
    /// Full-text rank multipliers by URL prefix. The agent serves store.softline.ru customers, while most of
    /// docs.softline.com is documentation for vendors and merchants (allsoft, checkout, payment, merchant-portal);
    /// the customer cabinet (/lk) is the exception. Keys are URLs without the scheme (":" is a section separator in
    /// configuration); configured entries are added to (or override) these defaults.
    /// </summary>
    public Dictionary<string, double> SourceBoosts { get; set; } = new()
    {
        ["store.softline.ru/"] = 2.0,
        ["docs.softline.com/ru-ru/lk"] = 1.5,
        // Articles learned from resolved dialogs (Knowledge.Learning): a short answer to exactly such a question,
        // confirmed by a manager — must not sink below long site pages that mention the same words more often.
        ["kb://auto/"] = 2.5,
    };

    /// <summary>Longer search_kb queries are rejected (400): the agent asks short questions, a pasted page is abuse.</summary>
    public int SearchMaxQueryChars { get; set; } = 1000;

    /// <summary>
    /// Budget for embedding the query; past it search_kb answers from full text alone instead of waiting for the model
    /// (the provider's own timeout and retries are much longer).
    /// </summary>
    public int SearchEmbeddingTimeoutMs { get; set; } = 5000;

    /// <summary>
    /// When more than this share of the pages listed in index.json have no markdown file (a half-copied or broken
    /// mount), indexing refuses to sync: otherwise the fragments of the missing pages would be deleted.
    /// </summary>
    public double MaxMissingPageShare { get; set; } = 0.1;

    /// <summary>Constant k of Reciprocal Rank Fusion: score = Σ 1 / (k + rank).</summary>
    public int RrfK { get; set; } = 60;
}
