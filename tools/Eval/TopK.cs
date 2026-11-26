using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eval;

/// <summary>
/// «Нужная группа в топ-5» without a model: POST /tools/search_products of the catalog with three queries per chat —
/// the client's raw text, the product name of the page the chat was opened on, and the query an agent would send
/// (agent_query, written during labeling). Only chats whose expected group exists in the feed (hint_cards &gt; 0) count.
/// </summary>
public sealed class TopK(HttpClient catalog, TextWriter log)
{
    public const string VariantText = "text";
    public const string VariantPage = "page";
    public const string VariantAgent = "agent";

    public async Task<TopKResults> RunAsync(IReadOnlyList<DatasetItem> items, int concurrency, CancellationToken ct)
    {
        var eligible = items.Where(i => i.ExpectedGroupHint is not null && i.HintCards > 0).ToList();
        var rows = new TopKRow[eligible.Count];
        string? mode = null;
        var done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, eligible.Count),
            new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct }, async (i, token) =>
            {
                var item = eligible[i];
                var probes = new List<TopKProbe>();
                foreach (var (variant, query) in Queries(item))
                {
                    var (hits, m) = await SearchAsync(query, token);
                    mode ??= m;
                    var rank = hits.FindIndex(h => HintMatcher.Matches(item.ExpectedGroupHint!, h.Name, h.Vendor, h.Url));
                    probes.Add(new TopKProbe(variant, query, rank < 0 ? null : rank + 1, hits.Select(h => h.Name).ToList()));
                }

                rows[i] = new TopKRow(item.Id, item.Scenario, item.ExpectedGroupHint!, probes);
                if (Interlocked.Increment(ref done) % 50 == 0)
                {
                    log.WriteLine($"topk: {done}/{eligible.Count}");
                }
            });

        var summary = new[] { VariantText, VariantPage, VariantAgent }
            .Select(v => Summarize(v, rows))
            .ToList();
        return new TopKResults(DateTimeOffset.Now, mode ?? "unknown", items.Count, eligible.Count,
            items.Count(i => i.ExpectedGroupHint is not null), summary, rows.ToList());
    }

    private static IEnumerable<(string Variant, string Query)> Queries(DatasetItem item)
    {
        yield return (VariantText, item.Text);
        if (!string.IsNullOrWhiteSpace(item.PageProduct))
        {
            yield return (VariantPage, item.PageProduct);
        }

        if (!string.IsNullOrWhiteSpace(item.AgentQuery))
        {
            yield return (VariantAgent, item.AgentQuery);
        }
    }

    private static TopKSummary Summarize(string variant, IReadOnlyList<TopKRow> rows)
    {
        var probes = rows.SelectMany(r => r.Probes.Where(p => p.Variant == variant).Select(p => (r.Scenario, p))).ToList();
        var byScenario = Scenarios.All.ToDictionary(s => s, s =>
        {
            var ps = probes.Where(x => x.Scenario == s).Select(x => x.p).ToList();
            return new HitRate(ps.Count, ps.Count(p => p.Rank is not null), ps.Count(p => p.Rank == 1));
        });
        var all = probes.Select(x => x.p).ToList();
        return new TopKSummary(variant, new HitRate(all.Count, all.Count(p => p.Rank is not null), all.Count(p => p.Rank == 1)), byScenario);
    }

    private async Task<(List<SearchHit> Hits, string Mode)> SearchAsync(string query, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await catalog.PostAsJsonAsync("/tools/search_products", new { query, limit = 5 }, ct);
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadFromJsonAsync<SearchResponse>(ct)
                           ?? throw new InvalidDataException("empty search_products response");
                return (body.Results.ToList(), body.Mode);
            }
            catch (HttpRequestException) when (attempt < 3)
            {
                await Task.Delay(500 * attempt, ct);
            }
        }
    }

    private sealed record SearchResponse(
        [property: JsonPropertyName("mode")] string Mode,
        [property: JsonPropertyName("results")] IReadOnlyList<SearchHit> Results);

    private sealed record SearchHit(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("vendor")] string? Vendor,
        [property: JsonPropertyName("url")] string? Url);
}

public sealed record HitRate(int N, int Top5, int Top1)
{
    public double Top5Share => N == 0 ? 0 : (double)Top5 / N;

    public double Top1Share => N == 0 ? 0 : (double)Top1 / N;
}

public sealed record TopKProbe(string Variant, string Query, int? Rank, IReadOnlyList<string> Top);

public sealed record TopKRow(long Id, string Scenario, string Hint, IReadOnlyList<TopKProbe> Probes);

public sealed record TopKSummary(string Variant, HitRate All, IReadOnlyDictionary<string, HitRate> ByScenario);

public sealed record TopKResults(
    DateTimeOffset At,
    string SearchMode,
    int Dataset,
    int Eligible,
    int WithHint,
    IReadOnlyList<TopKSummary> Summary,
    IReadOnlyList<TopKRow> Rows)
{
    public static TopKResults? Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<TopKResults>(File.ReadAllText(path)) : null;
}
