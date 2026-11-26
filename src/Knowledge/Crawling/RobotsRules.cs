using System.Text;
using System.Text.RegularExpressions;

namespace Knowledge.Crawling;

/// <summary>
/// Minimal robots.txt (RFC 9309): the group for our product token, else <c>*</c>; Allow/Disallow with <c>*</c> and
/// <c>$</c>; the longest matching rule wins, Allow wins a tie.
/// </summary>
public sealed class RobotsRules
{
    private readonly List<(bool Allow, string Pattern, Regex Regex)> _rules;

    private RobotsRules(List<(bool Allow, string Pattern, Regex Regex)> rules) => _rules = rules;

    public static RobotsRules AllowAll { get; } = new([]);

    public static RobotsRules DisallowAll { get; } = new([(false, "/", ToRegex("/"))]);

    public static RobotsRules Parse(string content, string userAgent)
    {
        var token = userAgent.Split('/', ' ')[0].ToLowerInvariant();
        var groups = new List<Group>();
        Group? current = null;
        var lastWasAgent = false;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine;
            var hash = line.IndexOf('#');
            if (hash >= 0)
            {
                line = line[..hash];
            }

            var colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();

            if (key == "user-agent")
            {
                if (current is null || !lastWasAgent)
                {
                    current = new Group();
                    groups.Add(current);
                }

                current.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }

            lastWasAgent = false;
            if (current is null || (key != "allow" && key != "disallow") || value.Length == 0)
            {
                continue; // An empty "Disallow:" allows everything.
            }

            current.Rules.Add((key == "allow", value));
        }

        var own = groups.Where(g => g.Agents.Any(a => a != "*" && token == a)).ToList();
        var chosen = own.Count > 0 ? own : groups.Where(g => g.Agents.Contains("*")).ToList();

        return new RobotsRules(chosen.SelectMany(g => g.Rules).Select(r => (r.Allow, r.Pattern, ToRegex(r.Pattern))).ToList());
    }

    public bool IsAllowed(Uri url)
    {
        var path = url.PathAndQuery;
        (bool Allow, int Length)? best = null;
        foreach (var (allow, pattern, regex) in _rules)
        {
            if (!regex.IsMatch(path))
            {
                continue;
            }

            if (best is null || pattern.Length > best.Value.Length || (pattern.Length == best.Value.Length && allow))
            {
                best = (allow, pattern.Length);
            }
        }

        return best?.Allow ?? true;
    }

    private static Regex ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                sb.Append(".*");
            }
            else if (c == '$' && i == pattern.Length - 1)
            {
                sb.Append('$');
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        return new Regex(sb.ToString(), RegexOptions.CultureInvariant);
    }

    private sealed class Group
    {
        public List<string> Agents { get; } = [];

        public List<(bool Allow, string Pattern)> Rules { get; } = [];
    }
}
