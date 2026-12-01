using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Core.Services;
using NYCDEPChatbot.Ingestion.Crawling;
using NYCDEPChatbot.Ingestion.Extraction;
using NYCDEPChatbot.Ingestion.Pipeline;
using NYCDEPChatbot.Tests.TestDoubles;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace NYCDEPChatbot.UnitTests.Ingestion;

public sealed class RobotsTxtRulesTests
{
    private const string Robots = """
        User-agent: *
        Disallow: /html/misc/
        Disallow: /private
        Allow: /private/public-info
        Disallow: /*.json$
        Crawl-delay: 2

        User-agent: BadBot
        Disallow: /
        """;

    [Theory]
    [InlineData("https://www.nyc.gov/site/dep/index.page", true)]
    [InlineData("https://www.nyc.gov/html/misc/page.html", false)]
    [InlineData("https://www.nyc.gov/private/x", false)]
    [InlineData("https://www.nyc.gov/private/public-info/a", true)]
    [InlineData("https://www.nyc.gov/data/file.json", false)]
    [InlineData("https://www.nyc.gov/data/file.json?x=1", true)]
    public void LongestMatchWins(string url, bool allowed) =>
        Assert.Equal(allowed, RobotsTxtRules.Parse(Robots, "NYCDEP-AI-Assistant-Crawler/1.0").IsAllowed(new Uri(url)));

    [Fact]
    public void CrawlDelay_IsRead() =>
        Assert.Equal(TimeSpan.FromSeconds(2), RobotsTxtRules.Parse(Robots, "NYCDEP-AI-Assistant-Crawler/1.0").CrawlDelay);

    [Fact]
    public void SpecificUserAgentGroup_TakesPrecedence() =>
        Assert.False(RobotsTxtRules.Parse(Robots, "BadBot/2.0").IsAllowed(new Uri("https://www.nyc.gov/site/dep/index.page")));
}

public sealed class HtmlContentExtractorTests
{
    private const string Page = """
        <html><head><title>How to Pay - DEP</title><script>var x = 1;</script></head>
        <body>
          <div class="agency-header"><nav class="nav"><a href="/site/dep/index.page">Home</a> Menu</nav></div>
          <div class="main"><div class="container content-container">
            <div class="span3 agencies-about-links"><ul><li><a href="/site/dep/water/drinking-water.page">Water</a></li></ul></div>
            <div class="agencies-about-share">Share Print</div>
            <div class="span9 about-main-image"><div class="span6 about-description">
              <h1>How to Pay</h1>
              <p>You can pay your water and sewer bill in several ways.</p>
              <h2>Pay Online</h2>
              <p>Use <a href="https://a826-umax.dep.nyc.gov/">My DEP Account</a> to pay with a bank account.</p>
              <ul><li>Credit card</li><li>Debit card</li></ul>
              <h2>Rates</h2>
              <table><tr><th>Service</th><th>Rate</th></tr><tr><td>Water</td><td>$4.81</td></tr></table>
              <a href="/assets/dep/downloads/pdf/pay-my-bills/payment-options.pdf">Payment options (PDF)</a>
            </div></div>
          </div></div>
          <div class="span9 footer-links">Directory of City Agencies Contact NYC Government</div>
          <footer>Copyright 2026 The City of New York</footer>
        </body></html>
        """;

    private static ExtractedDocument Extract(string html, string url = "https://www.nyc.gov/site/dep/pay-my-bills/how-to-pay.page") =>
        new HtmlContentExtractor().Extract(new CrawledResource
        {
            RequestedUrl = new Uri(url),
            FinalUrl = new Uri(url),
            CanonicalUrl = url,
            Kind = ContentKind.Html,
            Content = Encoding.UTF8.GetBytes(html),
        });

    [Fact]
    public void ExtractsTitleHeadingsParagraphsListsAndTables()
    {
        var doc = Extract(Page);

        Assert.Equal("How to Pay", doc.Title);
        Assert.Equal("Pay My Bills", doc.Section);
        var text = doc.FullText;
        Assert.Contains("You can pay your water and sewer bill in several ways.", text);
        Assert.Contains("Use My DEP Account to pay with a bank account.", text);
        Assert.Contains("- Credit card", text);
        Assert.Contains("Water | $4.81", text);
        Assert.Contains(doc.Sections, s => s.Heading == "Pay Online");
    }

    [Fact]
    public void RemovesNavigationFooterSidebarAndScripts()
    {
        var text = Extract(Page).FullText;

        Assert.DoesNotContain("Menu", text);
        Assert.DoesNotContain("Copyright", text);
        Assert.DoesNotContain("Directory of City Agencies", text);
        Assert.DoesNotContain("var x", text);
        Assert.DoesNotContain("Share Print", text);
    }

    [Fact]
    public void CollectsAbsoluteLinksForDiscovery()
    {
        var links = Extract(Page).Links.Select(l => l.Url.AbsoluteUri).ToList();

        Assert.Contains("https://www.nyc.gov/site/dep/water/drinking-water.page", links);
        Assert.Contains("https://www.nyc.gov/assets/dep/downloads/pdf/pay-my-bills/payment-options.pdf", links);
    }

    [Fact]
    public void LineBreaksInHeadings_BecomeSpaces() =>
        Assert.Equal("Lisa F. Garcia Commissioner", Extract("<html><body><div class=\"content-container\"><h1>Lisa F. Garcia<br /><span>Commissioner</span></h1><p>Bio text here.</p></div></body></html>").Title);

    [Fact]
    public void DetectsSoft404Pages() =>
        Assert.True(Extract("<html><head><link href=\"/assets/home/css/pages/error-404.css\"/><title>Page Not Found</title></head><body><p>Sorry</p></body></html>").IsErrorPage);
}

public sealed class PdfContentExtractorTests
{
    [Fact]
    public void ExtractsTextPerPageAndUsesLinkTextAsTitle()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.Letter);
        page.AddText("Annual Drinking Water Quality Report", 14, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        var bytes = builder.Build();

        var doc = new PdfContentExtractor(MsOptions.Create(new CrawlerOptions()), NullLogger<PdfContentExtractor>.Instance).Extract(new CrawledResource
        {
            RequestedUrl = new Uri("https://www.nyc.gov/assets/dep/downloads/pdf/water/report.pdf"),
            FinalUrl = new Uri("https://www.nyc.gov/assets/dep/downloads/pdf/water/report.pdf"),
            CanonicalUrl = "https://www.nyc.gov/assets/dep/downloads/pdf/water/report.pdf",
            Kind = ContentKind.Pdf,
            Content = bytes,
            LinkText = "2025 Water Quality Report",
        });

        Assert.Equal("2025 Water Quality Report", doc.Title);
        Assert.Equal("Water", doc.Section);
        Assert.Contains("Annual Drinking Water Quality Report", doc.FullText);
    }
}

public sealed class ChunkerTests
{
    private static ExtractedDocument Doc(params ExtractedSection[] sections) => new()
    {
        CanonicalUrl = "https://www.nyc.gov/site/dep/water/drinking-water.page",
        SourceUrl = "https://www.nyc.gov/site/dep/water/drinking-water.page",
        Title = "Drinking Water",
        Kind = ContentKind.Html,
        Section = "Water",
        Sections = sections,
    };

    [Fact]
    public void ChunksRespectTargetSize_AndCarryTitleAndHeadingContext()
    {
        var paragraphs = Enumerable.Range(0, 30).Select(i => $"Paragraph {i}. " + new string('w', 180)).ToList();
        var chunker = new ParagraphTextChunker(MsOptions.Create(new ChunkingOptions { TargetChunkCharacters = 800, MaxChunkCharacters = 1200, OverlapCharacters = 250 }));

        var chunks = chunker.Chunk(Doc(new ExtractedSection("Quality", paragraphs)), "hash", DateTimeOffset.UtcNow);

        Assert.True(chunks.Count > 3);
        Assert.All(chunks, c => Assert.True(c.Content.Length <= 1200, $"{c.Content.Length}"));
        Assert.All(chunks, c => Assert.StartsWith("Drinking Water › Quality", c.Content));
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.ChunkNumber));
        Assert.All(chunks, c => Assert.Equal("hash", c.ContentHash));
    }

    [Fact]
    public void ChunkIds_AreDeterministicPerUrlAndIndex()
    {
        var chunker = new ParagraphTextChunker(MsOptions.Create(new ChunkingOptions()));
        var a = chunker.Chunk(Doc(new ExtractedSection(null, ["Some meaningful paragraph about water quality and testing."])), "h", DateTimeOffset.UtcNow);
        var b = chunker.Chunk(Doc(new ExtractedSection(null, ["Different text but same position in the same page."])), "h2", DateTimeOffset.UtcNow);

        Assert.Equal(a[0].Id, b[0].Id);
        Assert.Matches("^[a-f0-9]{32}-0000$", a[0].Id);
    }

    [Fact]
    public void OversizedParagraph_IsSplitOnSentences()
    {
        var sentence = "The water supply system includes many reservoirs. ";
        var paragraph = string.Concat(Enumerable.Repeat(sentence, 80));
        var chunker = new ParagraphTextChunker(MsOptions.Create(new ChunkingOptions { TargetChunkCharacters = 600, MaxChunkCharacters = 900 }));

        var chunks = chunker.Chunk(Doc(new ExtractedSection("Supply", [paragraph])), "h", DateTimeOffset.UtcNow);

        Assert.True(chunks.Count >= 4);
        Assert.All(chunks, c => Assert.True(c.Content.Length <= 900 + 40));
    }
}

/// <summary>
/// Incremental ingestion. Expected: new pages added, unchanged pages skipped (no re-embedding), changed pages replaced,
/// removed pages deleted, transient failures retained, and unapproved URLs never indexed.
/// </summary>
public sealed class IngestionPipelineTests
{
    private const string PageA = "https://www.nyc.gov/site/dep/water/drinking-water.page";
    private const string PageB = "https://www.nyc.gov/site/dep/pay-my-bills/how-to-pay.page";
    private const string PageC = "https://www.nyc.gov/site/dep/environment/air.page";

    private readonly FakeCrawler _crawler = new();
    private readonly FakeEmbeddingGenerator _embeddings = new();
    private readonly FakeIndexWriter _index = new();
    private readonly IngestionOptions _options = new() { MinSeenRatioForDeletion = 0.5 };

    private IngestionPipeline Pipeline()
    {
        var urlPolicy = new UrlPolicy(MsOptions.Create(new KnowledgeSourceOptions()));
        return new IngestionPipeline(
            _crawler,
            [new HtmlContentExtractor()],
            new ParagraphTextChunker(MsOptions.Create(new ChunkingOptions())),
            _embeddings,
            new FakeIndexManager(),
            _index,
            urlPolicy,
            MsOptions.Create(_options),
            NullLogger<IngestionPipeline>.Instance);
    }

    private async Task<IngestionRunReport> RunAsync()
    {
        var report = new IngestionRunReport();
        await Pipeline().RunAsync(report, TestContext.Current.CancellationToken);
        return report;
    }

    private static string Para(string text) => $"<p>{text} This sentence makes the paragraph long enough to index.</p>";

    [Fact]
    public async Task FirstRun_AddsAllPages()
    {
        _crawler.Resources = [FakeCrawler.Html(PageA, Para("Water is tested.")), FakeCrawler.Html(PageB, Para("Pay online."))];

        var report = await RunAsync();

        Assert.Equal(2, report.Added);
        Assert.Equal(2, _index.Chunks.Values.Select(c => c.CanonicalUrl).Distinct().Count());
        Assert.All(_index.Chunks.Values, c => Assert.False(c.ContentVector.IsEmpty));
    }

    [Fact]
    public async Task UnchangedPages_AreNotReEmbedded()
    {
        _crawler.Resources = [FakeCrawler.Html(PageA, Para("Water is tested."))];
        await RunAsync();
        var embeddingCalls = _embeddings.Calls;

        var report = await RunAsync();

        Assert.Equal(1, report.Unchanged);
        Assert.Equal(embeddingCalls, _embeddings.Calls);
    }

    [Fact]
    public async Task ChangedPage_IsReplacedAndStaleChunksDeleted()
    {
        var longBody = string.Concat(Enumerable.Range(0, 20).Select(i => Para($"Section {i} " + new string('x', 150))));
        _crawler.Resources = [FakeCrawler.Html(PageA, longBody)];
        await RunAsync();
        var before = _index.Chunks.Count;

        _crawler.Resources = [FakeCrawler.Html(PageA, Para("Now much shorter."))];
        var report = await RunAsync();

        Assert.Equal(1, report.Updated);
        Assert.True(before > 1);
        Assert.Single(_index.Chunks);
        Assert.Contains("Now much shorter", _index.Chunks.Values.Single().Content);
    }

    [Fact]
    public async Task RemovedPage_IsDeleted_ButTransientFailuresAreRetained()
    {
        _crawler.Resources = [FakeCrawler.Html(PageA, Para("A")), FakeCrawler.Html(PageB, Para("B")), FakeCrawler.Html(PageC, Para("C"))];
        await RunAsync();

        _crawler.Resources = [FakeCrawler.Html(PageA, Para("A")), FakeCrawler.Html(PageB, Para("B"))];
        _crawler.FailedUrls = [];
        var report = await RunAsync();
        Assert.Equal(1, report.SourcesDeleted);
        Assert.DoesNotContain(_index.Chunks.Values, c => c.CanonicalUrl == PageC);

        _crawler.Resources = [FakeCrawler.Html(PageA, Para("A"))];
        _crawler.FailedUrls = [PageB];
        report = await RunAsync();
        Assert.Equal(0, report.SourcesDeleted);
        Assert.Contains(_index.Chunks.Values, c => c.CanonicalUrl == PageB);
    }

    [Fact]
    public async Task MassDisappearance_SkipsDeletionForSafety()
    {
        _crawler.Resources = [FakeCrawler.Html(PageA, Para("A")), FakeCrawler.Html(PageB, Para("B")), FakeCrawler.Html(PageC, Para("C"))];
        await RunAsync();

        _crawler.Resources = [FakeCrawler.Html(PageA, Para("A"))];
        var report = await RunAsync();

        Assert.True(report.DeletionSkippedForSafety);
        Assert.Equal(3, _index.Chunks.Values.Select(c => c.CanonicalUrl).Distinct().Count());
    }

    [Fact]
    public async Task AbortedCrawl_NeverDeletes()
    {
        _crawler.Resources = [FakeCrawler.Html(PageA, Para("A")), FakeCrawler.Html(PageB, Para("B"))];
        await RunAsync();

        _crawler.Resources = [];
        _crawler.ThrowAfterYield = new CrawlAbortedException("site down");
        await Assert.ThrowsAsync<CrawlAbortedException>(RunAsync);

        Assert.Equal(2, _index.Chunks.Values.Select(c => c.CanonicalUrl).Distinct().Count());
    }

    [Fact]
    public async Task UnapprovedUrl_IsNeverIndexed()
    {
        _crawler.Resources = [FakeCrawler.Html("https://www.nyc.gov/site/doh/index.page", Para("Health dept."))];

        var report = await RunAsync();

        Assert.Empty(_index.Chunks);
        Assert.Equal(1, report.Skipped);
    }

    [Fact]
    public async Task DuplicateContentAtDifferentUrls_IsIndexedOnce()
    {
        _crawler.Resources = [FakeCrawler.Html(PageA, Para("Same")), FakeCrawler.Html("https://www.nyc.gov/site/dep/water/drinking-water-copy.page", Para("Same"))];

        var report = await RunAsync();

        Assert.Equal(1, report.Duplicates);
        Assert.Single(_index.Chunks.Values.Select(c => c.CanonicalUrl).Distinct());
    }

    [Fact]
    public async Task ErrorPages_AreSkipped()
    {
        var notFound = FakeCrawler.Html(PageA, "<p>Sorry</p>", "Page Not Found") with { };
        _crawler.Resources = [notFound];

        var report = await RunAsync();

        Assert.Empty(_index.Chunks);
        Assert.Equal(1, report.Skipped);
    }
}
