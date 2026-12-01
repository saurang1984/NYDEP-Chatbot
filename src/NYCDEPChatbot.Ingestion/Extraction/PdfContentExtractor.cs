using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace NYCDEPChatbot.Ingestion.Extraction;

/// <summary>Extracts text from allowlisted DEP PDF documents, one section per page.</summary>
public sealed partial class PdfContentExtractor(IOptions<CrawlerOptions> options, ILogger<PdfContentExtractor> logger) : IContentExtractor
{
    private readonly CrawlerOptions _options = options.Value;

    public bool CanExtract(ContentKind kind) => kind == ContentKind.Pdf;

    public ExtractedDocument Extract(CrawledResource resource)
    {
        var sections = new List<ExtractedSection>();
        string? metadataTitle = null;

        try
        {
            using var pdf = PdfDocument.Open(resource.Content);
            metadataTitle = pdf.Information.Title;

            foreach (var page in pdf.GetPages().Take(_options.MaxPdfPages))
            {
                var text = ContentOrderTextExtractor.GetText(page);
                var paragraphs = ParagraphBreak().Split(text)
                    .Select(p => Whitespace().Replace(p, " ").Trim())
                    .Where(p => p.Length > 2)
                    .ToList();

                if (paragraphs.Count > 0)
                {
                    sections.Add(new ExtractedSection($"Page {page.Number}", paragraphs));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Unable to read PDF {Url}", resource.FinalUrl);
        }

        var fileName = Path.GetFileNameWithoutExtension(resource.FinalUrl.AbsolutePath).Replace('-', ' ').Replace('_', ' ');
        var title = FirstUseful(resource.LinkText, metadataTitle) ?? fileName;

        return new ExtractedDocument
        {
            CanonicalUrl = resource.CanonicalUrl,
            SourceUrl = resource.FinalUrl.AbsoluteUri,
            Title = title.Length > 200 ? title[..200] : title,
            Kind = ContentKind.Pdf,
            Section = UrlPolicy.DeriveSection(resource.CanonicalUrl),
            Sections = sections,
        };
    }

    private static string? FirstUseful(params string?[] candidates) =>
        candidates
            .Select(c => c is null ? null : Whitespace().Replace(c, " ").Trim())
            .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && c.Length > 3 &&
                                 !c.Equals("here", StringComparison.OrdinalIgnoreCase) &&
                                 !c.Equals("click here", StringComparison.OrdinalIgnoreCase) &&
                                 !c.Equals("download", StringComparison.OrdinalIgnoreCase) &&
                                 !c.Equals("pdf", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(\r?\n){2,}")]
    private static partial Regex ParagraphBreak();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
