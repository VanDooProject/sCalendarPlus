namespace SCalenderPlus.Application.WebImport;

/// <summary>robots.txt (RFC 9309): whether a path may be fetched by a user agent.</summary>
public static class RobotsRules
{
    /// <param name="product">The product token of the user agent, e.g. <c>sCalendarPlusBot</c>.</param>
    /// <param name="pathAndQuery">The path (and query) to fetch.</param>
    public static bool IsAllowed(string robots, string product, string pathAndQuery)
    {
        ArgumentNullException.ThrowIfNull(robots);
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        var own = new List<(bool Allow, string Path)>();
        var everyone = new List<(bool Allow, string Path)>();
        var (ownGroup, everyoneGroup, inRules, ownFound) = (false, false, false, false);
        foreach (var raw in robots.Split('\n'))
        {
            var line = raw.Split('#', 2)[0].Trim();
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var (key, value) = (line[..colon].Trim().ToLowerInvariant(), line[(colon + 1)..].Trim());
            if (key == "user-agent")
            {
                if (inRules)
                {
                    (ownGroup, everyoneGroup, inRules) = (false, false, false);
                }

                ownGroup |= value.Equals(product, StringComparison.OrdinalIgnoreCase);
                everyoneGroup |= value == "*";
                ownFound |= ownGroup;
            }
            else if (key is "allow" or "disallow")
            {
                inRules = true;
                if (value.Length > 0)
                {
                    var rule = (key == "allow", value);
                    if (ownGroup)
                    {
                        own.Add(rule);
                    }

                    if (everyoneGroup)
                    {
                        everyone.Add(rule);
                    }
                }
            }
        }

        // The longest matching rule wins; allow wins a tie.
        var match = (ownFound ? own : everyone)
            .Where(r => Matches(r.Path, pathAndQuery))
            .OrderByDescending(r => r.Path.Length).ThenByDescending(r => r.Allow)
            .Select(r => (bool?)r.Allow).FirstOrDefault();
        return match ?? true;
    }

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var parts = (anchored ? pattern[..^1] : pattern).Split('*');
        if (!path.StartsWith(parts[0], StringComparison.Ordinal))
        {
            return false;
        }

        var position = parts[0].Length;
        for (var i = 1; i < parts.Length; i++)
        {
            if (anchored && i == parts.Length - 1)
            {
                return path.Length - parts[i].Length >= position && path.EndsWith(parts[i], StringComparison.Ordinal);
            }

            var found = path.IndexOf(parts[i], position, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            position = found + parts[i].Length;
        }

        return !anchored || position == path.Length;
    }
}
