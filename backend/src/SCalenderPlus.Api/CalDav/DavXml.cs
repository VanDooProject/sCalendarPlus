using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SCalenderPlus.Api.CalDav;

/// <summary>Names and reading/writing of the WebDAV XML bodies (RFC 4918, 4791, 6578).</summary>
internal static class DavXml
{
    public static readonly XNamespace D = "DAV:";
    public static readonly XNamespace C = "urn:ietf:params:xml:ns:caldav";
    public static readonly XNamespace CS = "http://calendarserver.org/ns/";
    public static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    /// <summary>Largest request document (a multiget of a few thousand hrefs).</summary>
    public const int MaxRequestCharacters = 2 * 1024 * 1024;

    /// <summary>The request document; null for an empty body.</summary>
    /// <exception cref="XmlException">Not well-formed, too large, or with a DTD.</exception>
    public static async Task<XElement?> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxRequestCharacters)
            {
                throw new XmlException("The request is too large.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        if (buffer.Length == 0)
        {
            return null;
        }

        buffer.Position = 0;
        using var reader = XmlReader.Create(buffer, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxRequestCharacters });
        return XDocument.Load(reader).Root;
    }

    public static async Task WriteAsync(HttpResponse response, int status, XElement root, CancellationToken cancellationToken)
    {
        root.SetAttributeValue(XNamespace.Xmlns + "d", D.NamespaceName);
        root.SetAttributeValue(XNamespace.Xmlns + "c", C.NamespaceName);
        root.SetAttributeValue(XNamespace.Xmlns + "cs", CS.NamespaceName);
        root.SetAttributeValue(XNamespace.Xmlns + "ical", Apple.NamespaceName);
        response.StatusCode = status;
        response.ContentType = "application/xml; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        var body = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString(SaveOptions.DisableFormatting));
        response.ContentLength = body.Length;
        await response.Body.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }

    public static XElement Href(string path) => new(D + "href", path);

    public static XElement Status(int code) => new(D + "status", $"HTTP/1.1 {code} {Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(code)}");

    /// <summary>Text without the characters XML 1.0 cannot carry.</summary>
    public static string Clean(string text) =>
        text.All(XmlConvert.IsXmlChar) ? text : CleanSlow(text);

    private static string CleanSlow(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (XmlConvert.IsXmlChar(text[i]))
            {
                result.Append(text[i]);
            }
            else if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
            {
                result.Append(text[i]).Append(text[++i]);
            }
        }

        return result.ToString();
    }
}
