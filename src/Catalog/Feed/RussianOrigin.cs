using System.Text.RegularExpressions;

namespace Catalog.Feed;

// Where the "Russian product" flag of a card comes from, in priority order.
public static class RussianSource
{
    // An offer has "Номер записи в реестре отечественного ПО" in the feed (in_ru_registry).
    public const string Registry = "registry";

    // An offer name or description says it is in the Russian software registry ("реестровый №", "РРПО", ...).
    public const string Name = "name";

    // The card vendor is in the curated list Data/russian-vendors.txt.
    public const string VendorList = "vendor_list";
}

// Curated list of Russian vendors, matched against the feed <vendor> exactly after normalization
// (case, «» and other quotes, ё, spacing): not a substring, so "Softline computers" is not "Softline".
public sealed partial class RussianVendors
{
    public const string DefaultPath = "Data/russian-vendors.txt";

    public static readonly RussianVendors Empty = new([]);

    private readonly HashSet<string> _names;

    public RussianVendors(IEnumerable<string> names)
    {
        _names = names.Select(Normalize).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
    }

    public int Count => _names.Count;

    public bool Contains(string? vendor) => vendor is not null && _names.Contains(Normalize(vendor));

    // One vendor per line; "#" starts a comment (whole line or the rest of a line).
    public static RussianVendors Parse(IEnumerable<string> lines) =>
        new(lines.Select(l => l.Split('#', 2)[0].Trim()).Where(l => l.Length > 0));

    // Relative paths are resolved against the application directory (the file is copied to the output).
    public static RussianVendors Load(string? path)
    {
        var full = Path.IsPathRooted(path ?? DefaultPath) ? path! : Path.Combine(AppContext.BaseDirectory, path ?? DefaultPath);
        return File.Exists(full) ? Parse(File.ReadLines(full)) : throw new FileNotFoundException("Russian vendors list not found", full);
    }

    public static string Normalize(string vendor)
    {
        var text = vendor.Replace("&amp;", "&").Replace('ё', 'е').Replace('Ё', 'Е').ToLowerInvariant();
        text = QuotesRegex().Replace(text, "");
        return SpacesRegex().Replace(text, " ").Trim();
    }

    [GeneratedRegex("[«»\"'“”„]")]
    private static partial Regex QuotesRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();
}

// Pure: is a card a Russian product, and why.
public static partial class RussianOrigin
{
    // Sources in RussianSource priority order; empty = not known to be Russian.
    public static string[] Sources(IReadOnlyList<GroupOffer> offers, string? vendor, RussianVendors vendors)
    {
        var sources = new List<string>(3);
        if (offers.Any(o => o.InRuRegistry))
        {
            sources.Add(RussianSource.Registry);
        }

        if (offers.Any(o => MentionsRegistry(o.Name) || MentionsRegistry(o.Description)))
        {
            sources.Add(RussianSource.Name);
        }

        if (vendors.Contains(vendor) || offers.Any(o => vendors.Contains(o.Vendor)))
        {
            sources.Add(RussianSource.VendorList);
        }

        return sources.ToArray();
    }

    // "реестровый № в Едином реестре российских программ", "включено в реестр рос. ПО", "(Реестр)", "ОС реестр", "РРПО".
    // A bare "реестр" is not enough: the feed also has "Росреестр", "ИС Реестр имущества",
    // "фильтрация по реестру запрещенных сайтов".
    public static bool MentionsRegistry(string? text) => text is not null && RegistryRegex().IsMatch(text);

    [GeneratedRegex(
        @"\bРРПО\b|\bреестров\w*\s*(?:№|номер)|\bреестр\w*\s+(?:российск|отечествен|рос\b)|\(\s*реестр\s*\)|\bОС\s+реестр\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RegistryRegex();
}
