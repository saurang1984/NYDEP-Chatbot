namespace NYCDEPChatbot.Ingestion.Crawling;

/// <summary>
/// Minimal robots.txt implementation (RFC 9309): user-agent groups, Allow/Disallow with longest-match
/// precedence, '*' and '$' wildcards, and Crawl-delay.
/// </summary>
public sealed class RobotsTxtRules
{
    private readonly List<(bool Allow, string Pattern)> _rules;

    private RobotsTxtRules(List<(bool Allow, string Pattern)> rules, TimeSpan? crawlDelay)
    {
        _rules = rules;
        CrawlDelay = crawlDelay;
    }

    public static RobotsTxtRules AllowAll { get; } = new([], null);

    public TimeSpan? CrawlDelay { get; }

    public static RobotsTxtRules Parse(string content, string userAgent)
    {
        var token = userAgent.Split('/', ' ')[0].Trim().ToLowerInvariant();
        var groups = new List<(List<string> Agents, List<(bool, string)> Rules, TimeSpan? Delay)>();
        (List<string> Agents, List<(bool, string)> Rules, TimeSpan? Delay)? current = null;
        var lastWasAgent = false;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();

            switch (key)
            {
                case "user-agent":
                    if (current is null || !lastWasAgent)
                    {
                        current = ([], [], null);
                        groups.Add(current.Value);
                    }

                    current.Value.Agents.Add(value.ToLowerInvariant());
                    lastWasAgent = true;
                    break;
                case "allow" or "disallow" when current is not null:
                    if (value.Length > 0)
                    {
                        current.Value.Rules.Add((key == "allow", value));
                    }

                    lastWasAgent = false;
                    break;
                case "crawl-delay" when current is not null:
                    if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                    {
                        var index = groups.FindIndex(g => ReferenceEquals(g.Agents, current.Value.Agents));
                        current = (current.Value.Agents, current.Value.Rules, TimeSpan.FromSeconds(Math.Min(seconds, 30)));
                        groups[index] = current.Value;
                    }

                    lastWasAgent = false;
                    break;
                default:
                    lastWasAgent = false;
                    break;
            }
        }

        var specific = groups.Where(g => g.Agents.Any(a => a != "*" && token.Contains(a, StringComparison.Ordinal))).ToList();
        var selected = specific.Count > 0 ? specific : groups.Where(g => g.Agents.Contains("*")).ToList();

        return new RobotsTxtRules(
            selected.SelectMany(g => g.Rules).ToList(),
            selected.Select(g => g.Delay).FirstOrDefault(d => d.HasValue));
    }

    public bool IsAllowed(Uri uri)
    {
        var path = uri.PathAndQuery;
        (bool Allow, int Length)? best = null;

        foreach (var (allow, pattern) in _rules)
        {
            if (!Matches(path, pattern))
            {
                continue;
            }

            var length = pattern.Length;
            if (best is null || length > best.Value.Length || (length == best.Value.Length && allow))
            {
                best = (allow, length);
            }
        }

        return best?.Allow ?? true;
    }

    private static bool Matches(string path, string pattern)
    {
        var anchored = pattern.EndsWith('$');
        var body = anchored ? pattern[..^1] : pattern;
        var parts = body.Split('*');
        var position = 0;

        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (i == 0)
            {
                if (!path.StartsWith(part, StringComparison.Ordinal))
                {
                    return false;
                }

                position = part.Length;
                continue;
            }

            var found = path.IndexOf(part, position, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            position = found + part.Length;
        }

        return !anchored || position == path.Length || (parts.Length > 1 && parts[^1].Length == 0);
    }
}
