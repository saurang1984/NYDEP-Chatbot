using Microsoft.Extensions.Logging.Abstractions;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Core.Options;
using NYCDEPChatbot.Infrastructure.Foundry;
using NYCDEPChatbot.Infrastructure.Search;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace NYCDEPChatbot.UnitTests.Infrastructure;

public sealed class QueryAnalyzerParsingTests
{
    [Fact]
    public void Parse_MapsAllFields()
    {
        const string json = """
            {"detected_language_code":"es","response_language_code":"es","response_language_name":"Spanish","scope":"in_scope",
             "prompt_injection":false,"search_query":"how to pay water bill","refusal_message":"Solo...","insufficient_evidence_message":"No pude...","reason":"billing"}
            """;

        var analysis = OpenAIQueryAnalyzer.Parse(json, "¿Cómo pago?");

        Assert.Equal("es", analysis.ResponseLanguageCode);
        Assert.Equal(QueryScope.InScope, analysis.Scope);
        Assert.Equal("how to pay water bill", analysis.SearchQuery);
        Assert.False(analysis.IsFallback);
    }

    [Theory]
    [InlineData("out_of_scope", QueryScope.OutOfScope)]
    [InlineData("greeting", QueryScope.Greeting)]
    [InlineData("in_scope", QueryScope.InScope)]
    public void Parse_Scope(string scope, QueryScope expected)
    {
        var json = $$"""{"detected_language_code":"en","response_language_code":"en","response_language_name":"English","scope":"{{scope}}","prompt_injection":true,"search_query":"","refusal_message":"","insufficient_evidence_message":"","reason":""}""";
        var analysis = OpenAIQueryAnalyzer.Parse(json, "original");

        Assert.Equal(expected, analysis.Scope);
        Assert.True(analysis.PromptInjectionDetected);
        Assert.Equal("original", analysis.SearchQuery);
    }

    [Fact]
    public void ExplicitLanguageRequest_IsHonoured()
    {
        const string json = """{"detected_language_code":"en","response_language_code":"zh-CN","response_language_name":"Chinese","scope":"in_scope","prompt_injection":false,"search_query":"q","refusal_message":"","insufficient_evidence_message":"","reason":""}""";
        Assert.Equal("zh", OpenAIQueryAnalyzer.Parse(json, "Answer in Chinese: is tap water safe?").ResponseLanguageCode);
    }
}

public sealed class SearchIndexDefinitionTests
{
    [Fact]
    public void Index_HasRequiredFieldsVectorAndSemanticConfiguration()
    {
        var manager = new AzureSearchIndexManager(
            null!,
            MsOptions.Create(new NYCDEPChatbot.Core.Options.SearchOptions()),
            MsOptions.Create(new FoundryOptions { OpenAIEndpoint = "https://acct.openai.azure.com/openai/v1/" }),
            NullLogger<AzureSearchIndexManager>.Instance);

        var index = manager.BuildIndex();
        var names = index.Fields.Select(f => f.Name).ToList();

        foreach (var required in new[] { "id", "title", "content", "sourceUrl", "canonicalUrl", "section", "contentType", "lastCrawledUtc", "contentHash", "chunkNumber", "contentVector" })
        {
            Assert.Contains(required, names);
        }

        var vector = index.Fields.Single(f => f.Name == "contentVector");
        Assert.Equal(1536, vector.VectorSearchDimensions);
        Assert.Equal("nycdep-vector-profile", vector.VectorSearchProfileName);
        Assert.Equal("nycdep-semantic", index.SemanticSearch.Configurations.Single().Name);
        Assert.Equal(new Uri("https://acct.openai.azure.com"), ((Azure.Search.Documents.Indexes.Models.AzureOpenAIVectorizer)index.VectorSearch.Vectorizers.Single()).Parameters.ResourceUri);
        Assert.True(index.Fields.Single(f => f.Name == "id").IsKey);
    }
}
