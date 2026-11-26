using System.Globalization;
using Catalog.Feed;

namespace Catalog.Tools;

// Choice: a set of text values per variant (multi-valued: {"Продление", "Обновление"}), a slot picks variants containing it.
// Size: a numeric range per variant (users "до 50" = [50, 50], a node band "10–14" = [10, 14]); a slot N picks the range
// containing N, otherwise the nearest step above.
public enum DimKind { Choice, Size }

public readonly record struct SizeRange(int Min, int Max)
{
    public bool Contains(int n) => n >= Min && n <= Max;

    public bool IsBand => Max > Min;

    public object Value => IsBand ? $"{Min}–{Max}" : Min;

    public override string ToString() => IsBand ? $"{Min}–{Max}" : Min.ToString(CultureInfo.InvariantCulture);
}

// One parameter variants of a card differ by: a normalized column or a raw feed param.
public sealed record OfferDim(string Key, string Label, DimKind Kind, int Order, Func<GroupOffer, IReadOnlyList<string>>? Choices = null,
    Func<GroupOffer, SizeRange?>? Size = null)
{
    public IReadOnlyList<string> ChoicesOf(GroupOffer o) => Choices?.Invoke(o) ?? [];

    public SizeRange? SizeOf(GroupOffer o) => Size?.Invoke(o);

    public bool Has(GroupOffer o) => Kind == DimKind.Choice ? ChoicesOf(o).Count > 0 : SizeOf(o) is not null;

    // Same signature = indistinguishable by this dim.
    public string Signature(GroupOffer o) => Kind == DimKind.Choice
        ? string.Join("\u0001", ChoicesOf(o).Select(SlotSynonyms.Norm).Distinct().Order(StringComparer.Ordinal))
        : SizeOf(o)?.ToString() ?? "";

    // Values present among the offers: choices sorted, sizes by Min.
    public IReadOnlyList<object> Values(IEnumerable<GroupOffer> offers)
    {
        if (Kind == DimKind.Choice)
        {
            var values = offers.SelectMany(ChoicesOf).DistinctBy(SlotSynonyms.Norm).Cast<object>();
            return ProductGroupBuilder.SortValues(values);
        }

        return offers.Select(SizeOf).OfType<SizeRange>().Distinct().OrderBy(r => r.Min).ThenBy(r => r.Max)
            .Select(r => r.Value).ToList();
    }
}

// The dims of a card in the order the agent asks about them: license type / org type -> users -> nodes -> term ->
// platform -> raw feed params (fewer values first).
public static class OfferDims
{
    public const string LicenseType = "license_type";
    public const string OrgType = "org_type";
    public const string Users = "users";
    public const string Nodes = "nodes";
    public const string Term = "term_months";
    public const string Platform = "platform";

    // Raw params with more values than this are noise (serial numbers, SKUs): never asked about.
    public const int MaxRawValues = ProductGroupBuilder.MaxParamValues;

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["license"] = LicenseType,
        ["тип лицензии"] = LicenseType,
        ["org"] = OrgType,
        ["organization"] = OrgType,
        ["тип организации"] = OrgType,
        ["users_max"] = Users,
        ["user_count"] = Users,
        ["пользователи"] = Users,
        ["nodes_max"] = Nodes,
        ["узлы"] = Nodes,
        ["term"] = Term,
        ["срок"] = Term,
        ["платформа"] = Platform,
    };

    public static readonly IReadOnlyList<OfferDim> Normalized =
    [
        new(LicenseType, "Тип лицензии", DimKind.Choice, 0, Choices: o => o.LicenseType),
        new(OrgType, "Тип организации", DimKind.Choice, 1, Choices: o => o.OrgType),
        new(Users, "Число пользователей", DimKind.Size, 2, Size: o => o.UsersMax is { } u ? new SizeRange(u, u) : null),
        new(Nodes, "Число узлов", DimKind.Size, 3, Size: NodesBand),
        new(Term, "Срок, мес.", DimKind.Size, 4, Size: o => o.TermMonths is { } t ? new SizeRange(t, t) : null),
        new(Platform, "Платформа", DimKind.Choice, 5, Choices: o => o.Platform is { } p ? [p] : []),
    ];

    // Normalized dims plus every raw param (except those behind normalized columns) with at most MaxRawValues values.
    public static IReadOnlyList<OfferDim> For(IReadOnlyList<GroupOffer> offers)
    {
        var raw = offers
            .SelectMany(o => o.Params.Keys)
            .Where(k => !ProductGroupBuilder.NormalizedSourceParams.Contains(k))
            .Distinct(StringComparer.Ordinal)
            .Select(k => new OfferDim(k, k, DimKind.Choice, 0, Choices: o => RawValues(o, k)))
            .Select(d => (Dim: d, Count: d.Values(offers).Count))
            .Where(x => x.Count is > 0 and <= MaxRawValues)
            .OrderBy(x => x.Count)
            .ThenBy(x => x.Dim.Key, StringComparer.Ordinal)
            .Select((x, i) => x.Dim with { Order = Normalized.Count + i });

        return Normalized.Concat(raw).ToList();
    }

    public static OfferDim? Find(IReadOnlyList<OfferDim> dims, string slotKey)
    {
        var key = Aliases.TryGetValue(slotKey.Trim(), out var alias) ? alias : slotKey.Trim();
        return dims.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    // "К-во узлов": ["10", ..., "14"] is a band priced per node; nodes_max alone is a single step.
    public static SizeRange? NodesBand(GroupOffer o)
    {
        if (o.Params.TryGetValue(OfferNormalizer.NodesParam, out var values))
        {
            var numbers = values.Select(OfferNormalizer.ParsePositiveInt).OfType<int>().ToList();
            if (numbers.Count > 0)
            {
                return new SizeRange(numbers.Min(), numbers.Max());
            }
        }

        return o.NodesMax is { } n ? new SizeRange(n, n) : null;
    }

    private static IReadOnlyList<string> RawValues(GroupOffer o, string key) =>
        o.Params.TryGetValue(key, out var values)
            ? values.Select(OfferNormalizer.Clean).OfType<string>().Select(GroupNamer.NormalizeText).Where(v => v.Length > 0).ToList()
            : [];
}
