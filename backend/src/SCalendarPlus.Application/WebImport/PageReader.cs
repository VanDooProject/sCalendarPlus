using System.Globalization;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace SCalendarPlus.Application.WebImport;

/// <param name="StructuredEvents">schema.org events embedded as JSON-LD.</param>
/// <param name="Text">The readable text, with links as <c>text (url)</c>.</param>
public sealed record PageContent(IReadOnlyList<ExtractedEvent> StructuredEvents, string Text);

/// <summary>Turns HTML into what the import needs (docs/architecture/llm-import.md §1, steps 3 and 4).</summary>
public static class PageReader
{
    private static readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "template", "svg", "iframe", "object", "form", "nav", "footer", "head", "button", "select",
    };

    private static readonly HashSet<string> _blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "br", "dd", "div", "dl", "dt", "figure", "h1", "h2", "h3", "h4", "h5", "h6",
        "header", "hr", "li", "main", "ol", "p", "pre", "section", "table", "tr", "ul",
    };

    public static PageContent Read(string html, Uri pageUrl)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(pageUrl);
        using var document = new HtmlParser().ParseDocument(html);
        var events = new List<ExtractedEvent>();
        foreach (var script in document.QuerySelectorAll("script[type='application/ld+json' i]"))
        {
            try
            {
                using var json = JsonDocument.Parse(script.TextContent, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                CollectEvents(json.RootElement, pageUrl, events, depth: 0);
            }
            catch (JsonException)
            {
                // A broken block does not make the page unusable: its text is still read.
            }
        }

        var text = new StringBuilder();
        if (document.Title is { Length: > 0 } title)
        {
            text.Append(title.Trim()).Append('\n');
        }

        if (document.Body is { } body)
        {
            Append(body, pageUrl, text);
        }

        return new PageContent(events, Tidy(text));
    }

    /// <summary>Cuts at a line end so that no entry is torn apart.</summary>
    public static (string Text, bool Truncated) Truncate(string text, int maxCharacters)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= maxCharacters)
        {
            return (text, false);
        }

        var end = text.LastIndexOf('\n', maxCharacters - 1);
        return (text[..(end > maxCharacters / 2 ? end : maxCharacters)], true);
    }

    private static void Append(INode root, Uri pageUrl, StringBuilder text)
    {
        // Iterative: the nesting depth of a hostile page must not overflow the stack.
        var stack = new Stack<(INode Node, bool Closing)>();
        stack.Push((root, false));
        while (stack.TryPop(out var entry))
        {
            var (node, closing) = entry;
            if (node is IText leaf)
            {
                text.Append(leaf.Data.Replace('\n', ' ').Replace('\r', ' '));
                continue;
            }

            if (node is not IElement element)
            {
                continue;
            }

            if (closing)
            {
                if (element is IHtmlAnchorElement && Link(element.GetAttribute("href"), pageUrl) is { } url)
                {
                    text.Append(" (").Append(url).Append(')');
                }

                text.Append(_blocks.Contains(element.LocalName) ? "\n" : element.LocalName is "td" or "th" ? " | " : string.Empty);
                continue;
            }

            if (_ignored.Contains(element.LocalName) || IsHidden(element))
            {
                continue;
            }

            if (_blocks.Contains(element.LocalName))
            {
                text.Append('\n');
            }

            if (element.LocalName == "time" && element.GetAttribute("datetime") is { Length: > 0 and < 60 } machineTime)
            {
                text.Append('[').Append(machineTime).Append("] ");
            }

            stack.Push((element, true));
            for (var i = element.ChildNodes.Length - 1; i >= 0; i--)
            {
                stack.Push((element.ChildNodes[i], false));
            }
        }
    }

    private static bool IsHidden(IElement element) =>
        element.HasAttribute("hidden")
        || string.Equals(element.GetAttribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase)
        || (element.GetAttribute("style") is { } style && style.Replace(" ", string.Empty, StringComparison.Ordinal).Contains("display:none", StringComparison.OrdinalIgnoreCase));

    private static string? Link(string? href, Uri pageUrl) =>
        href is { Length: > 0 and <= 500 } && !href.StartsWith('#') && Uri.TryCreate(pageUrl, href, out var url) && url.Scheme is "http" or "https"
            ? url.AbsoluteUri
            : null;

    private static string Tidy(StringBuilder text)
    {
        var lines = text.ToString().Split('\n')
            .Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(line => line.Length > 0 && line != "|");
        return string.Join('\n', lines);
    }

    private static void CollectEvents(JsonElement element, Uri pageUrl, List<ExtractedEvent> events, int depth)
    {
        if (depth > 6)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectEvents(item, pageUrl, events, depth + 1);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (IsEvent(element) && Text(element, "startDate") is not null)
        {
            events.Add(ToEvent(element, pageUrl));
            return;
        }

        foreach (var container in new[] { "@graph", "itemListElement", "item", "event", "events", "subEvent", "mainEntity" })
        {
            if (element.TryGetProperty(container, out var nested))
            {
                CollectEvents(nested, pageUrl, events, depth + 1);
            }
        }
    }

    private static bool IsEvent(JsonElement element)
    {
        if (!element.TryGetProperty("@type", out var type))
        {
            return false;
        }

        var types = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(AsText) : [AsText(type)];
        return types.Any(t => t is not null && (t.EndsWith("Event", StringComparison.Ordinal) || t is "Festival" or "EventSeries"));
    }

    private static ExtractedEvent ToEvent(JsonElement element, Uri pageUrl)
    {
        var start = Text(element, "startDate");
        var status = Text(element, "eventStatus") ?? string.Empty;
        var url = Text(element, "url");
        return new ExtractedEvent(
            Text(element, "name"),
            start,
            Text(element, "endDate"),
            AllDay: start is { Length: <= 10 },
            Location: element.TryGetProperty("location", out var location) ? Place(location) : null,
            Description: Text(element, "description"),
            Url: url is not null && Uri.TryCreate(pageUrl, url, out var absolute) ? absolute.AbsoluteUri : null,
            Status: status.Contains("Cancelled", StringComparison.OrdinalIgnoreCase) ? "cancelled"
                : status.Contains("Postponed", StringComparison.OrdinalIgnoreCase) ? "postponed"
                : "confirmed",
            ExternalId: Text(element, "identifier") ?? Text(element, "@id"));
    }

    private static string? Place(JsonElement location)
    {
        if (location.ValueKind == JsonValueKind.Array)
        {
            return location.EnumerateArray().Select(Place).FirstOrDefault(p => p is not null);
        }

        if (location.ValueKind != JsonValueKind.Object)
        {
            return AsText(location);
        }

        var address = location.TryGetProperty("address", out var a)
            ? a.ValueKind == JsonValueKind.Object
                ? string.Join(", ", new[] { Text(a, "streetAddress"), string.Join(' ', new[] { Text(a, "postalCode"), Text(a, "addressLocality") }.Where(p => p is not null)) }.Where(p => !string.IsNullOrEmpty(p)))
                : AsText(a)
            : null;
        var parts = new[] { Text(location, "name"), address }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? AsText(value) : null;

    private static string? AsText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!.Trim(),
        JsonValueKind.Number => value.GetDouble().ToString(CultureInfo.InvariantCulture),
        _ => null,
    };
}
