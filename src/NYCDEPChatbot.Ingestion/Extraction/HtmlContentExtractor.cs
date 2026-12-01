using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Services;
using NYCDEPChatbot.Ingestion.Crawling;

namespace NYCDEPChatbot.Ingestion.Extraction;

/// <summary>
/// Extracts the main content of an NYC DEP page: title, headings, paragraphs, lists, and tables.
/// Navigation, header, footer, sidebars, share/print widgets, scripts and other boilerplate are removed.
/// </summary>
public sealed partial class HtmlContentExtractor : IContentExtractor
{
    // nyc.gov template chrome and generic boilerplate.
    private const string BoilerplateSelectors =
        "script, style, noscript, iframe, object, embed, svg, canvas, form, button, select, input, textarea, template, " +
        "nav, header, footer, aside, [role=navigation], [role=banner], [role=contentinfo], [role=search], " +
        ".agency-header, .main-header, .upper-header-black, .nav-outer, .global-input-search, .language-selector, " +
        "#google_translate_element, .google_translate_element, .agencies-about-links, .agencies-about-share, .share, " +
        ".print-event, .footer-links, .copyright, .footerwrap, .breadcrumb, .breadcrumbs, .pagination-container, " +
        ".loadmore-container, .filter-items, .social-icon, .sr-only, .visually-hidden, .skip-link, .header-search-input";

    private static readonly string[] ContentRootSelectors =
    [
        ".content-container", "main", "[role=main]", ".main", "#content", "body",
    ];

    private static readonly HashSet<string> BlockElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "li", "dt", "dd", "blockquote", "pre", "figcaption", "caption", "address",
    };

    private static readonly HashSet<string> Headings = new(StringComparer.OrdinalIgnoreCase) { "h1", "h2", "h3", "h4", "h5", "h6" };

    private static readonly HashSet<string> BoilerplateLines = new(StringComparer.OrdinalIgnoreCase)
    {
        "share", "print", "translate", "select language", "text-size", "search", "menu", "close", "back to top",
        "powered by translate", "email", "facebook", "twitter", "x", "linkedin",
    };

    private readonly HtmlParser _parser = new();

    public bool CanExtract(ContentKind kind) => kind == ContentKind.Html;

    public ExtractedDocument Extract(CrawledResource resource)
    {
        var html = WebsiteCrawler.Decode(resource.Content, resource.Charset);
        using var document = _parser.ParseDocument(html);

        var links = document.QuerySelectorAll("a[href]")
            .Select(a => (Href: a.GetAttribute("href"), Text: Normalize(a.TextContent)))
            .Where(l => !string.IsNullOrWhiteSpace(l.Href))
            .Select(l => Uri.TryCreate(resource.FinalUrl, l.Href, out var u) ? new DiscoveredLink(u, l.Text) : null)
            .OfType<DiscoveredLink>()
            .ToList();

        var isErrorPage = html.Contains("error-404", StringComparison.OrdinalIgnoreCase)
            || (document.Title?.Contains("Page Not Found", StringComparison.OrdinalIgnoreCase) ?? false);

        foreach (var element in document.QuerySelectorAll(BoilerplateSelectors).ToList())
        {
            element.Remove();
        }

        // <br> separates words visually (e.g. "Name<br/>Title" in headings); keep that separation in text.
        foreach (var br in document.QuerySelectorAll("br").ToList())
        {
            br.Replace(document.CreateTextNode("\n"));
        }

        var root = ContentRootSelectors.Select(s => document.QuerySelector(s)).FirstOrDefault(e => e is not null)
            ?? document.DocumentElement;

        // The DEP template puts the left-hand section menu in a span3 column; drop it if it survived.
        foreach (var sidebar in root.QuerySelectorAll(".span3").Where(e => e.QuerySelectorAll("a").Length > 3 && e.QuerySelectorAll("p").Length == 0).ToList())
        {
            sidebar.Remove();
        }

        var sections = new List<ExtractedSection>();
        string? heading = null;
        var blocks = new List<string>();
        var inline = new System.Text.StringBuilder();

        Walk(root);
        FlushInline();
        FlushSection();

        var h1 = Normalize(document.QuerySelector("h1")?.TextContent);
        var title = !string.IsNullOrWhiteSpace(h1) ? h1 : CleanTitle(document.Title);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = resource.CanonicalUrl;
        }

        return new ExtractedDocument
        {
            CanonicalUrl = resource.CanonicalUrl,
            SourceUrl = resource.FinalUrl.AbsoluteUri,
            Title = title,
            Kind = ContentKind.Html,
            Section = UrlPolicy.DeriveSection(resource.CanonicalUrl),
            Sections = sections,
            Links = links,
            IsErrorPage = isErrorPage,
        };

        void Walk(INode node)
        {
            foreach (var child in node.ChildNodes)
            {
                switch (child)
                {
                    case IText text:
                        inline.Append(text.Data);
                        break;
                    case IElement element when Headings.Contains(element.LocalName):
                        FlushInline();
                        FlushSection();
                        heading = Normalize(element.TextContent);
                        break;
                    case IElement element when element.LocalName == "table":
                        FlushInline();
                        AddTable(element);
                        break;
                    case IElement element when element.LocalName == "br":
                        inline.Append('\n');
                        break;
                    case IElement element when BlockElements.Contains(element.LocalName) && !HasBlockChildren(element):
                        FlushInline();
                        var prefix = element.LocalName == "li" ? "- " : string.Empty;
                        AddBlock(prefix + Normalize(element.TextContent));
                        break;
                    case IElement element when IsInline(element):
                        inline.Append(element.TextContent);
                        break;
                    case IElement element:
                        FlushInline();
                        Walk(element);
                        FlushInline();
                        break;
                }
            }
        }

        void AddTable(IElement table)
        {
            foreach (var row in table.QuerySelectorAll("tr"))
            {
                var cells = row.Children
                    .Where(c => c.LocalName is "td" or "th")
                    .Select(c => Normalize(c.TextContent))
                    .Where(c => c.Length > 0)
                    .ToList();
                if (cells.Count > 0)
                {
                    AddBlock(string.Join(" | ", cells));
                }
            }
        }

        void FlushInline()
        {
            if (inline.Length == 0)
            {
                return;
            }

            foreach (var line in inline.ToString().Split('\n'))
            {
                AddBlock(Normalize(line));
            }

            inline.Clear();
        }

        void AddBlock(string text)
        {
            if (text.Length < 2 || BoilerplateLines.Contains(text.Trim('-', ' ', '|')))
            {
                return;
            }

            if (blocks.Count > 0 && blocks[^1] == text)
            {
                return;
            }

            blocks.Add(text);
        }

        void FlushSection()
        {
            if (blocks.Count > 0)
            {
                sections.Add(new ExtractedSection(heading, blocks.ToList()));
            }

            blocks.Clear();
        }
    }

    private static bool HasBlockChildren(IElement element) =>
        element.Children.Any(c => BlockElements.Contains(c.LocalName) || Headings.Contains(c.LocalName) ||
                                  c.LocalName is "table" or "ul" or "ol" or "div" or "section");

    private static bool IsInline(IElement element) => element.LocalName is
        "a" or "span" or "strong" or "em" or "b" or "i" or "u" or "small" or "sup" or "sub" or "abbr" or "code" or "mark" or "time" or "q" or "cite" or "label" or "font";

    private static string CleanTitle(string? title)
    {
        var t = Normalize(title);
        foreach (var suffix in new[] { " - DEP", " - NYC DEP", " - NYC.gov" })
        {
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                t = t[..^suffix.Length];
            }
        }

        return t.Trim();
    }

    internal static string Normalize(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : Whitespace().Replace(WebUtility.HtmlDecode(text), " ").Trim();

    [GeneratedRegex(@"[\s\u00A0]+")]
    private static partial Regex Whitespace();
}
