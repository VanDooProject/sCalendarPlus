using System.Text;
using NodaTime;
using SCalendarPlus.Application.Feeds;

namespace SCalendarPlus.Application.CalDav;

/// <summary>
/// Compares and merges event objects as text, for the two-way sync (ical-caldav.md §4.3). Only the properties we
/// store count ("managed"); everything else in the remote object (attendees, alarms, conference links, X- properties)
/// is passed through untouched, line by line.
/// </summary>
public static class IcsMerge
{
    private static readonly string[] _texts = ["SUMMARY", "DESCRIPTION", "LOCATION", "URL", "STATUS", "TRANSP", "CATEGORIES"];

    /// <summary>Times and recurrence only make sense together, so they are replaced together.</summary>
    private static readonly string[] _times = ["DTSTART", "DTEND", "DURATION", "RRULE", "RDATE", "EXDATE", "EXRULE"];

    /// <summary>The managed content of our own rendering of an event: equal texts mean equal events.</summary>
    public static string Fingerprint(string text)
    {
        var result = new StringBuilder();
        foreach (var (key, ev) in Events(Parse(text)).OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            result.Append(key).Append('\n').AppendJoin('\n', Managed(ev, [.. _texts, .. _times])).Append("\n\n");
        }

        return result.ToString();
    }

    /// <summary>
    /// The remote object with what changed locally between <paramref name="before"/> and <paramref name="local"/> (both
    /// our renderings). A property that changed on both sides gets the local value; changed occurrences are taken over
    /// as a whole. Null when the remote text is no event object.
    /// </summary>
    public static string? Apply(string remote, string before, string local, Instant now)
    {
        var target = Parse(remote);
        var (old, current, theirs) = (Events(Parse(before)), Events(Parse(local)), Events(target));
        if (target is null || !theirs.TryGetValue(string.Empty, out var master) || !current.TryGetValue(string.Empty, out var ours))
        {
            return null;
        }

        old.TryGetValue(string.Empty, out var previous);
        foreach (var name in _texts.Where(name => Changed(previous, ours, name)))
        {
            Replace(master, ours, name);
            if (name == "DESCRIPTION")
            {
                master.Lines.RemoveAll(l => Name(l) == "X-ALT-DESC"); // the same text as HTML, now outdated
            }
        }

        var timesChanged = Changed(previous, ours, _times);
        if (timesChanged)
        {
            Replace(master, ours, _times);
        }

        if (timesChanged || Occurrences(old) != Occurrences(current))
        {
            var root = target.Children.Find(c => c.Children.Contains(master))!;
            root.Children.RemoveAll(c => c.Name == "VEVENT" && c != master);
            foreach (var (key, occurrence) in current.Where(e => e.Key.Length > 0))
            {
                root.Children.Add(Occurrence(occurrence, theirs.GetValueOrDefault(key), master));
            }
        }

        foreach (var ev in Events(target).Values)
        {
            Stamp(ev, now);
        }

        AddTimeZones(target.Children[0], Parse(local)!);
        return Write(target);
    }

    private static Node Occurrence(Node ours, Node? theirs, Node master)
    {
        var result = new Node("VEVENT");
        result.Lines.AddRange(theirs is null
            ? master.Lines.Where(l => Name(l) is "UID" or "ORGANIZER" or "ATTENDEE" or "SEQUENCE")
            : theirs.Lines.Where(l => !_texts.Contains(Name(l)) && !_times.Contains(Name(l)) && Name(l) != "RECURRENCE-ID"));
        result.Lines.AddRange(ours.Lines.Where(l => _texts.Contains(Name(l)) || _times.Contains(Name(l)) || Name(l) == "RECURRENCE-ID"));
        result.Children.AddRange(theirs?.Children ?? []);
        return result;
    }

    private static void Stamp(Node ev, Instant now)
    {
        var sequence = ev.Lines.Find(l => Name(l) == "SEQUENCE") is { } line && int.TryParse(line[(line.LastIndexOf(':') + 1)..].Trim(), out var value) ? value : 0;
        ev.Lines.RemoveAll(l => Name(l) is "SEQUENCE" or "DTSTAMP" or "LAST-MODIFIED");
        ev.Lines.Add($"DTSTAMP:{IcsWriter.FormatUtc(now)}");
        ev.Lines.Add($"LAST-MODIFIED:{IcsWriter.FormatUtc(now)}");
        ev.Lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"SEQUENCE:{sequence + 1}"));
    }

    private static void AddTimeZones(Node calendar, Node local)
    {
        static string? Id(Node zone) => zone.Lines.Find(l => Name(l) == "TZID");
        var known = calendar.Children.Where(c => c.Name == "VTIMEZONE").Select(Id).ToHashSet(StringComparer.Ordinal);
        calendar.Children.InsertRange(0, local.Children.SelectMany(c => c.Children).Where(c => c.Name == "VTIMEZONE" && !known.Contains(Id(c))));
    }

    private static bool Changed(Node? before, Node now, params string[] names) =>
        before is null || !Managed(before, names).SequenceEqual(Managed(now, names), StringComparer.Ordinal);

    private static void Replace(Node target, Node source, params string[] names)
    {
        target.Lines.RemoveAll(l => names.Contains(Name(l)));
        target.Lines.AddRange(source.Lines.Where(l => names.Contains(Name(l))));
    }

    private static string Occurrences(Dictionary<string, Node> events) => string.Join('\n', events
        .Where(e => e.Key.Length > 0)
        .OrderBy(e => e.Key, StringComparer.Ordinal)
        .Select(e => e.Key + "\n" + string.Join('\n', Managed(e.Value, [.. _texts, .. _times]))));

    private static IEnumerable<string> Managed(Node ev, string[] names) => ev.Lines.Where(l => names.Contains(Name(l))).Order(StringComparer.Ordinal);

    /// <summary>The events by the value of their <c>RECURRENCE-ID</c>; the master (or single event) has an empty key.</summary>
    private static Dictionary<string, Node> Events(Node? root)
    {
        var events = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var ev in root?.Children.SelectMany(c => c.Children).Where(c => c.Name == "VEVENT") ?? [])
        {
            events.TryAdd(ev.Lines.Find(l => Name(l) == "RECURRENCE-ID") is { } id ? id[(id.LastIndexOf(':') + 1)..].Trim() : string.Empty, ev);
        }

        return events;
    }

    private static string Name(string line)
    {
        var end = line.AsSpan().IndexOfAny(';', ':');
        return (end < 0 ? line : line[..end]).ToUpperInvariant();
    }

    /// <summary>A component with its unfolded lines, exactly as they were written.</summary>
    private sealed class Node(string name)
    {
        public string Name { get; } = name;

        public List<string> Lines { get; } = [];

        public List<Node> Children { get; } = [];
    }

    /// <returns>A nameless root above the <c>VCALENDAR</c>s, or null for text that is not balanced iCalendar.</returns>
    private static Node? Parse(string text)
    {
        var root = new Node(string.Empty);
        var open = new Stack<Node>([root]);
        foreach (var line in Unfold(text))
        {
            switch (Name(line))
            {
                case "BEGIN":
                    var child = new Node(line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().ToUpperInvariant());
                    open.Peek().Children.Add(child);
                    open.Push(child);
                    break;
                case "END":
                    if (open.Count == 1 || !string.Equals(open.Pop().Name, line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    break;
                default:
                    open.Peek().Lines.Add(line);
                    break;
            }
        }

        return open.Count == 1 && root.Children.Count > 0 ? root : null;
    }

    private static IEnumerable<string> Unfold(string text)
    {
        var current = new StringBuilder();
        foreach (var part in text.Split('\n'))
        {
            var line = part.TrimEnd('\r');
            if (line.Length > 0 && line[0] is ' ' or '\t')
            {
                current.Append(line, 1, line.Length - 1);
                continue;
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
            }

            current.Clear().Append(line);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static string Write(Node root)
    {
        var writer = new IcsWriter();
        void Write(Node node)
        {
            writer.Begin(node.Name);
            foreach (var line in node.Lines)
            {
                var colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    writer.Raw(line[..colon], line[(colon + 1)..]);
                }
            }

            node.Children.ForEach(Write);
            writer.End(node.Name);
        }

        root.Children.ForEach(Write);
        return writer.ToString();
    }
}
