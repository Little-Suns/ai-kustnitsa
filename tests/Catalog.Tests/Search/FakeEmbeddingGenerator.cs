using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Catalog.Tests.Search;

// Deterministic "semantic" embeddings: words are mapped to a few concepts by prefix, in any language, so
// "laptop" is close to "Ноутбук" although they share no full-text lexeme. Other words add a small hashed component.
public sealed partial class FakeEmbeddingGenerator(int dimensions) : IEmbeddingGenerator<string, Embedding<float>>
{
    private static readonly (string Prefix, int Concept)[] Concepts =
    [
        ("почт", 0), ("mail", 0), ("email", 0), ("mdaemon", 0), ("exchange", 0),
        ("антивирус", 1), ("kaspersky", 1), ("касперск", 1), ("virus", 1), ("dr.web", 1), ("защит", 1),
        ("linux", 2), ("операцион", 2), ("астра", 2), ("роса", 2), ("os", 2),
        ("ноутбук", 3), ("laptop", 3), ("notebook", 3),
    ];

    private const int ConceptCount = 4;

    public int Calls { get; private set; }

    public int Inputs { get; private set; }

    // When true, every call fails (provider down / no key): search must fall back to full-text.
    public bool Fail { get; set; }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (Fail)
        {
            throw new HttpRequestException("fake embeddings provider is down");
        }

        var list = values.ToList();
        Calls++;
        Inputs += list.Count;
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(list.Select(v => new Embedding<float>(Embed(v)))));
    }

    private float[] Embed(string text)
    {
        var vector = new float[dimensions];
        foreach (var word in WordRegex().Matches(text.ToLowerInvariant()).Select(m => m.Value))
        {
            var concept = Concepts.FirstOrDefault(c => word.StartsWith(c.Prefix, StringComparison.Ordinal));
            if (concept.Prefix is not null)
            {
                vector[concept.Concept] += 1f;
            }
            else
            {
                vector[ConceptCount + (int)((uint)StringComparer.Ordinal.GetHashCode(word) % (uint)(dimensions - ConceptCount))] += 0.05f;
            }
        }

        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm == 0)
        {
            vector[^1] = 1f;
            return vector;
        }

        return vector.Select(x => x / norm).ToArray();
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:\.[\p{L}\p{N}]+)*")]
    private static partial Regex WordRegex();
}
