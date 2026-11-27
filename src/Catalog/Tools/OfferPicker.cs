using System.Globalization;
using System.Text.RegularExpressions;
using Catalog.Feed;

namespace Catalog.Tools;

public abstract record PickResult;

// One variant chosen; Price is the offer's price as-is, Total = Price * Qty.
public sealed record PickMatch(GroupOffer Offer, int Qty, decimal Total, string? PricePer, IReadOnlyList<string> Adjusted,
    IReadOnlyList<string> Ignored) : PickResult;

// Several variants still fit: ask about these params (only the ones that really differ among them), most important first.
// More: keys of further differing params beyond the first MaxNeedParams (asked about after these are answered).
public sealed record PickNeed(IReadOnlyList<NeedParam> Need, IReadOnlyList<string> More, int Remaining, decimal? PriceMin,
    decimal? PriceMax, IReadOnlyList<string> Adjusted, IReadOnlyList<string> Ignored) : PickResult;

// The fitting variant exists but has no price: the agent hands off to a manager.
public sealed record PickUnavailable(GroupOffer Offer, string Reason, IReadOnlyList<string> Adjusted) : PickResult;

// No variant fits: unknown key, or a slot contradicts all variants still left (Slot, with the values that are left).
public sealed record PickNotFound(string Reason, string? Slot = null, IReadOnlyList<object>? Allowed = null) : PickResult;

// Options are set for "offer_id" only: variants identical by params but different by name.
public sealed record NeedParam(string Param, string Label, IReadOnlyList<object> Values, IReadOnlyList<NeedOption>? Options = null);

// InStock = false: priced, sold, but not on stock (a manager confirms delivery); null otherwise.
public sealed record NeedOption(long OfferId, string Name, decimal? Price, bool? InStock = null);

// Pure "сверка версий": the variants of one card + the customer's slots -> one offer, or what to ask next.
// The model never picks the offer or the price: they come from here, the price from the offer row.
public static partial class OfferPicker
{
    public const string OfferIdSlot = "offer_id";

    // Variants with identical params but different names are offered by id, at most this many.
    public const int MaxOptions = 10;

    // The agent asks one or two questions at a time: listing every differing param of an 800-variant card is noise.
    public const int MaxNeedParams = 4;

    private static readonly string[] OfferIdAliases = [OfferIdSlot, "variant", "вариант", "артикул"];

    public static PickResult Pick(IReadOnlyList<GroupOffer> variants, IReadOnlyDictionary<string, string?> slots, int? qty = null)
    {
        if (variants.Count == 0)
        {
            return new PickNotFound("У товара нет вариантов");
        }

        var dims = OfferDims.For(variants);
        var adjusted = new List<string>();
        var ignored = new List<string>();
        var anyDims = new HashSet<string>(StringComparer.Ordinal);
        var requests = new List<(OfferDim Dim, string Text)>();
        string? offerIdText = null;

        foreach (var (rawKey, rawValue) in slots)
        {
            var text = rawValue?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (OfferIdAliases.Contains(rawKey.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                offerIdText = text;
                continue;
            }

            var dim = OfferDims.Find(dims, rawKey);
            if (dim is null)
            {
                ignored.Add(rawKey);
            }
            else if (SlotSynonyms.IsAny(text))
            {
                anyDims.Add(dim.Key);
            }
            else
            {
                requests.Add((dim, text));
            }
        }

        if (offerIdText is not null)
        {
            var byId = long.TryParse(Digits(offerIdText), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? variants.FirstOrDefault(v => v.Id == id)
                : null;
            return byId is null
                ? new PickNotFound($"Варианта {offerIdText} нет у этого товара", OfferIdSlot,
                    variants.Select(v => (object)v.Id).Take(MaxOptions).ToList())
                : Final(byId, null, qty, adjusted, ignored, variants);
        }

        // Choices narrow first, then sizes pick their step among what is left.
        var candidates = variants.ToList();
        var applied = new List<string>();
        int? nodesRequested = null;
        foreach (var (dim, text) in requests.OrderBy(r => r.Dim.Kind).ThenBy(r => r.Dim.Order))
        {
            var step = dim.Kind == DimKind.Choice
                ? ApplyChoice(dim, text, candidates, variants, applied)
                : ApplySize(dim, text, candidates, applied);
            if (step.NotFound is not null)
            {
                return step.NotFound;
            }

            candidates = step.Candidates;
            if (!step.Ignored)
            {
                applied.Add($"{dim.Key}={step.Value}");
            }

            if (step.Note is not null)
            {
                adjusted.Add(step.Note);
            }

            if (step.Ignored)
            {
                ignored.Add(dim.Key);
            }

            if (dim.Key == OfferDims.Nodes && step.Requested is { } n)
            {
                nodesRequested = n;
            }
        }

        if (candidates.Count == 1)
        {
            return Final(candidates[0], nodesRequested, qty, adjusted, ignored, variants);
        }

        var asked = requests.Select(r => r.Dim.Key).Concat(anyDims).ToHashSet(StringComparer.Ordinal);
        var differing = Differing(dims.Where(d => !asked.Contains(d.Key)), candidates)
            .Select(d => new NeedParam(d.Key, d.Label, d.Values(candidates)))
            .ToList();

        // A param present in only some variants with a single value ("Сертификаты: ФСТЭК" on one media pack) is not
        // a question worth asking while real choices remain.
        var choices = differing.Where(p => p.Values.Count > 1).ToList();
        if (choices.Count > 0)
        {
            differing = choices;
        }

        var need = differing.Take(MaxNeedParams).ToList();
        var more = differing.Skip(MaxNeedParams).Select(p => p.Param).ToList();

        if (need.Count == 0)
        {
            // Nothing left to ask by params. Same name = duplicates: take the cheapest sellable.
            // Different names ("продление подписки" vs "продление просроченной подписки"): the customer picks by id.
            // Same name and params but different prices (KES Cloud: quantity bands the feed does not describe):
            // the code cannot tell which price applies, so a manager does.
            if (candidates.Select(c => SlotSynonyms.Norm(c.Name)).Distinct().Count() == 1)
            {
                // An in-stock duplicate decides the price; out-of-stock copies (often stale prices) only if none is in stock.
                var priced = candidates.Where(ProductGroupBuilder.IsSellable).ToList();
                var inStock = priced.Where(c => c.Available).ToList();
                var prices = (inStock.Count > 0 ? inStock : priced).Select(c => c.Price).Distinct().Count();
                return prices <= 1
                    ? Final(Cheapest(candidates), nodesRequested, qty, adjusted, ignored, variants)
                    : new PickUnavailable(Cheapest(candidates),
                        $"В фиде {candidates.Count} одинаковых позиций с разной ценой (вероятно, ступени по количеству) — цену уточнит менеджер",
                        adjusted);
            }

            var options = candidates
                .OrderByDescending(ProductGroupBuilder.IsSellable)
                .ThenByDescending(c => c.Available)
                .ThenBy(c => c.Price)
                .ThenBy(c => c.Id)
                .Take(MaxOptions)
                .Select(c => ProductGroupBuilder.IsSellable(c)
                    ? new NeedOption(c.Id, c.Name, c.Price, c.Available ? null : false)
                    : new NeedOption(c.Id, c.Name, null))
                .ToList();
            need.Add(new NeedParam(OfferIdSlot, "Вариант", options.Select(o => (object)o.OfferId).ToList(), options));
        }

        var sellable = candidates.Where(ProductGroupBuilder.IsSellable).ToList();
        return new PickNeed(need, more, candidates.Count,
            sellable.Count > 0 ? sellable.Min(c => c.Price) : null,
            sellable.Count > 0 ? sellable.Max(c => c.Price) : null,
            adjusted, ignored);
    }

    // Dims whose values split the candidates; a dim splitting them exactly like an earlier one
    // ("Тип поставки" vs "Способ доставки") is skipped.
    public static IReadOnlyList<OfferDim> Differing(IEnumerable<OfferDim> dims, IReadOnlyList<GroupOffer> candidates)
    {
        var result = new List<OfferDim>();
        var partitions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dim in dims.OrderBy(d => d.Order))
        {
            var signatures = candidates.Select(dim.Signature).ToList();
            var distinct = signatures.Distinct(StringComparer.Ordinal).ToList();
            if (distinct.Count < 2 || !candidates.Any(dim.Has))
            {
                continue;
            }

            var partition = string.Join(",", signatures.Select(s => distinct.IndexOf(s)));
            if (partitions.Add(partition))
            {
                result.Add(dim);
            }
        }

        return result;
    }

    private sealed record Step(List<GroupOffer> Candidates, string? Value = null, string? Note = null, bool Ignored = false,
        int? Requested = null, PickNotFound? NotFound = null);

    private static string Context(List<string> applied) => applied.Count == 0 ? "" : $" (с учётом: {string.Join(", ", applied)})";

    private static Step ApplyChoice(OfferDim dim, string text, List<GroupOffer> candidates, IReadOnlyList<GroupOffer> all, List<string> applied)
    {
        var left = dim.Values(candidates).Cast<string>().ToList();
        if (left.Count == 0)
        {
            // None of the remaining variants has this param: nothing to filter by.
            return new Step(candidates, Ignored: true);
        }

        var value = SlotSynonyms.Resolve(dim.Key, text, left);

        // Gov / academic / non-profit prices are special programs; a commercial license is sold to any organization.
        // Not to "частный" when a home license exists: that may be a private person.
        if (value is null && dim.Key == OfferDims.OrgType && left.FirstOrDefault(v => SlotSynonyms.Norm(v) == "коммерческая") is { } commercial
            && !(SlotSynonyms.MentionsPrivate(text) && left.Any(v => SlotSynonyms.Norm(v) == "для дома")))
        {
            var matched = candidates.Where(c => dim.ChoicesOf(c).Contains(commercial)).ToList();
            return new Step(matched, commercial, $"{dim.Key}: для «{text}» отдельного варианта нет → «{commercial}»");
        }

        if (value is null)
        {
            var inGroup = SlotSynonyms.Resolve(dim.Key, text, dim.Values(all).Cast<string>().ToList());
            var reason = inGroup is null
                ? $"{dim.Label}: «{text}» нет среди вариантов"
                : $"{dim.Label}: «{inGroup}» есть у товара, но не в сочетании с другими выбранными параметрами{Context(applied)}";
            return new Step(candidates, NotFound: new PickNotFound(reason, dim.Key, left.Cast<object>().ToList()));
        }

        var norm = SlotSynonyms.Norm(value);
        var matching = candidates.Where(c => dim.ChoicesOf(c).Any(v => SlotSynonyms.Norm(v) == norm)).ToList();
        var note = SlotSynonyms.Norm(text) == norm ? null : $"{dim.Key}: «{text}» → «{value}»";
        return new Step(matching, value, note);
    }

    private static Step ApplySize(OfferDim dim, string text, List<GroupOffer> candidates, List<string> applied)
    {
        var ranges = candidates.Select(dim.SizeOf).OfType<SizeRange>().Distinct().OrderBy(r => r.Min).ToList();
        if (ranges.Count == 0)
        {
            return new Step(candidates, Ignored: true);
        }

        var allowed = ranges.Select(r => r.Value).ToList();
        var n = dim.Key == OfferDims.Term ? ParseTerm(text) : ParseCount(text);
        if (n is not { } wanted)
        {
            return new Step(candidates, NotFound: new PickNotFound($"{dim.Label}: «{text}» — не число", dim.Key, allowed));
        }

        var exact = candidates.Where(c => dim.SizeOf(c) is { } r && r.Contains(wanted)).ToList();
        if (exact.Count > 0)
        {
            return new Step(exact, wanted.ToString(CultureInfo.InvariantCulture), Requested: wanted);
        }

        var above = ranges.Where(r => r.Min > wanted).Select(r => r.Min).DefaultIfEmpty(-1).Min();
        if (above < 0)
        {
            return new Step(candidates, NotFound: new PickNotFound(
                $"{dim.Label}: {wanted} больше максимального ({ranges.Max(r => r.Max)}){Context(applied)}", dim.Key, allowed));
        }

        var stepped = candidates.Where(c => dim.SizeOf(c)?.Min == above).ToList();
        var stepLabel = dim.SizeOf(stepped[0])!.Value.ToString();
        return new Step(stepped, stepLabel, $"{dim.Key}: {wanted} → ближайшая ступень сверху {stepLabel}", Requested: wanted);
    }

    private static PickResult Final(GroupOffer offer, int? nodesRequested, int? qty, List<string> adjusted, List<string> ignored,
        IReadOnlyList<GroupOffer> variants)
    {
        if (!ProductGroupBuilder.IsSellable(offer))
        {
            return new PickUnavailable(offer, "Нет цены в фиде", adjusted);
        }

        // A node band ("10–14 узлов") is priced per node: the quantity is the node count, nodes ?? qty ?? band.Min,
        // and it must lie in the band (qty = 1 "one license" would give a quote for one node of a 10-node minimum).
        string? pricePer = null;
        var count = qty ?? 1;
        if (OfferDims.NodesBand(offer) is { IsBand: true } band)
        {
            pricePer = "узел";
            if (nodesRequested is { } nodes)
            {
                // The nodes slot already chose this band (or the nearest step above it).
                count = Math.Max(nodes, band.Min);
                adjusted.Add(qty is { } q && q != count
                    ? $"qty: цена за узел, количество = числу узлов {count} (qty {q} не учтено)"
                    : $"qty: цена за узел, количество = {count}");
            }
            else if (qty is null)
            {
                count = band.Min;
                adjusted.Add($"qty: цена за узел, количество = {count}");
            }
            else if (qty < band.Min)
            {
                count = band.Min;
                adjusted.Add($"qty: цена за узел, позиция на {band} узлов — количество {qty} → {count}");
            }
            else if (qty > band.Max)
            {
                var bands = variants.Select(OfferDims.NodesBand).OfType<SizeRange>().Distinct().OrderBy(r => r.Min).ToList();
                var hint = bands.FirstOrDefault(r => r.Contains(qty.Value)) is { Max: > 0 } fit
                    ? $"для {qty} узлов — вариант на {fit} узлов (pick_offer со slots.nodes = {qty})"
                    : $"больше {bands.Max(r => r.Max)} узлов вариантов нет";
                return new PickNotFound($"Число узлов: позиция {offer.Id} — на {band} узлов, а qty = {qty}; {hint}",
                    OfferDims.Nodes, bands.Select(r => r.Value).ToList());
            }
        }

        return new PickMatch(offer, count, offer.Price * count, pricePer, adjusted, ignored);
    }

    private static GroupOffer Cheapest(IEnumerable<GroupOffer> candidates) =>
        candidates.OrderByDescending(ProductGroupBuilder.IsSellable).ThenByDescending(c => c.Available).ThenBy(c => c.Price)
            .ThenBy(c => c.Id).First();

    // "50", "50 пользователей", "1 000" -> 50 / 1000.
    public static int? ParseCount(string text) =>
        int.TryParse(Digits(NumberRegex().Match(text).Value), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    // Months: "12" -> 12, "1 год" -> 12, "2 года" -> 24, "год" -> 12.
    public static int? ParseTerm(string text)
    {
        var t = SlotSynonyms.Norm(text);
        if (t is "год" or "на год" or "year" or "1 year")
        {
            return 12;
        }

        return OfferNormalizer.ParseTermMonths(t) ?? ParseCount(t);
    }

    private static string Digits(string text) => new(text.Where(char.IsAsciiDigit).ToArray());

    [GeneratedRegex(@"\d[\d  ]*")]
    private static partial Regex NumberRegex();
}
