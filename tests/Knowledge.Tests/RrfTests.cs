using Knowledge.Search;

namespace Knowledge.Tests;

public sealed class RrfTests
{
    [Fact]
    public void Document_found_by_both_retrievers_beats_a_single_first_place()
    {
        IReadOnlyList<string> fullText = ["a", "b", "c"];
        IReadOnlyList<string> vector = ["d", "b", "a"];

        var fused = Rrf.Fuse([fullText, vector], k: 60);

        Assert.Equal(["a", "b", "d", "c"], fused.Select(f => f.Key));
    }

    [Fact]
    public void Score_is_sum_of_reciprocal_ranks()
    {
        var fused = Rrf.Fuse<string>([["a", "b"], ["b"]], k: 60);

        Assert.Equal(1.0 / 61 + 1.0 / 62, fused.Single(f => f.Key == "b").Score, 10);
        Assert.Equal(1.0 / 61, fused.Single(f => f.Key == "a").Score, 10);
    }

    [Fact]
    public void Ties_keep_the_order_of_the_first_ranking()
    {
        var fused = Rrf.Fuse<string>([["x"], ["y"]], k: 60);

        Assert.Equal(["x", "y"], fused.Select(f => f.Key));
    }

    [Fact]
    public void Single_ranking_keeps_its_order()
    {
        var fused = Rrf.Fuse<int>([[3, 1, 2]]);

        Assert.Equal([3, 1, 2], fused.Select(f => f.Key));
    }
}
