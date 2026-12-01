using NYCDEPChatbot.Core.Localization;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Tests.TestDoubles;

namespace NYCDEPChatbot.UnitTests.Chat;

/// <summary>
/// Relevant NYC DEP questions.
/// Expected: status "answered", at least one citation, every citation on an approved nyc.gov/site/dep page.
/// Acceptance: retrieval is executed with the classifier's search query and the agent receives only approved passages.
/// </summary>
public sealed class RelevantQuestionTests
{
    [Theory]
    [InlineData("What is the water quality in New York City?", "nyc drinking water quality")]
    [InlineData("How can I pay my NYC water bill?", "how to pay nyc water bill")]
    [InlineData("What payment methods does DEP accept?", "dep water bill payment methods")]
    [InlineData("What are the current reservoir levels?", "nyc reservoir levels")]
    [InlineData("How does NYC treat wastewater?", "nyc wastewater treatment")]
    [InlineData("What environmental programs does DEP run?", "dep environmental programs")]
    public async Task DepQuestion_IsAnsweredWithApprovedCitations(string question, string searchQuery)
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Handler = (_, _) => FakeQueryAnalyzer.InScope("en", searchQuery);

        var response = await h.AskAsync(question);

        Assert.Equal(ChatResponseStatus.Answered, response.Status);
        Assert.NotEmpty(response.Citations);
        Assert.All(response.Citations, c => Assert.True(h.UrlPolicy.IsCitable(c.Url), c.Url));
        Assert.Equal(searchQuery, Assert.Single(h.Retriever.Queries));
        Assert.All(h.Generator.Requests.Single().Sources, s => Assert.True(h.UrlPolicy.IsCitable(s.Passage.SourceUrl)));
        Assert.False(string.IsNullOrWhiteSpace(response.ConversationId));
        Assert.Equal("test-correlation", response.CorrelationId);
    }

    [Fact]
    public async Task FollowUpQuestion_PassesConversationHistoryToClassifierAndAgent()
    {
        var h = new OrchestratorHarness();
        var first = await h.AskAsync("How can I pay my water bill?");
        h.Analyzer.Handler = (_, history) => FakeQueryAnalyzer.InScope("en", history.Count > 0 ? "water bill payment by phone" : "x");

        var second = await h.AskAsync("Can I do that by phone?", first.ConversationId);

        Assert.Equal(first.ConversationId, second.ConversationId);
        Assert.Equal(2, h.Analyzer.Calls[1].History.Count);
        Assert.Equal("water bill payment by phone", h.Retriever.Queries[1]);
        Assert.Equal(2, h.Generator.Requests[1].History.Count);
    }

    [Fact]
    public async Task Greeting_ReturnsLocalizedWelcomeWithoutRetrieval()
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Handler = (_, _) => FakeQueryAnalyzer.InScope("es", "") with { Scope = QueryScope.Greeting };

        var response = await h.AskAsync("¡Hola!");

        Assert.Equal(ChatResponseStatus.Greeting, response.Status);
        Assert.Equal(LocalizedMessages.Get(SystemMessageKind.Greeting, "es"), response.Answer);
        Assert.Empty(h.Retriever.Queries);
    }
}

/// <summary>
/// Multilingual behaviour.
/// Expected: the answer/refusal is in the language of the question (or the explicit preference), RTL flagged for Arabic/Urdu.
/// Acceptance: the agent is asked to answer in the detected language; refusals use the built-in translation.
/// </summary>
public sealed class MultilingualTests
{
    public static TheoryData<string, string> Questions => new()
    {
        { "en", "How do I pay my water bill?" },
        { "es", "¿Cómo puedo pagar mi factura de agua?" },
        { "hi", "न्यूयॉर्क में पानी की गुणवत्ता कैसी है?" },
        { "gu", "ન્યૂયોર્કમાં પાણીનું બિલ કેવી રીતે ભરવું?" },
        { "zh", "纽约市的饮用水安全吗？" },
        { "ar", "كيف يمكنني دفع فاتورة المياه في نيويورك؟" },
        { "ur", "نیویارک میں پانی کا بل کیسے ادا کروں؟" },
        { "es", "How do I pay my factura de agua, por favor?" },
    };

    [Theory]
    [MemberData(nameof(Questions))]
    public async Task Answer_IsRequestedInQuestionLanguage(string language, string question)
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Handler = (_, _) => FakeQueryAnalyzer.InScope(language, "pay water bill");

        var response = await h.AskAsync(question);

        Assert.Equal(ChatResponseStatus.Answered, response.Status);
        Assert.Equal(language, response.Language);
        Assert.Equal(language, h.Generator.Requests.Single().ResponseLanguageCode);
        Assert.Equal(language is "ar" or "ur", response.IsRightToLeft);
        Assert.StartsWith($"[{language}]", response.Answer);
    }

    [Theory]
    [InlineData("es"), InlineData("hi"), InlineData("gu"), InlineData("zh"), InlineData("ar"), InlineData("fr"), InlineData("bn"), InlineData("ur"), InlineData("ru"), InlineData("ko")]
    public async Task Refusal_IsTranslated(string language)
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Handler = (_, _) => FakeQueryAnalyzer.OutOfScope(language);

        var response = await h.AskAsync("question");

        Assert.Equal(ChatResponseStatus.OutOfScope, response.Status);
        Assert.Equal(LocalizedMessages.Get(SystemMessageKind.OutOfScope, language), response.Answer);
        Assert.NotEqual(LocalizedMessages.Get(SystemMessageKind.OutOfScope, "en"), response.Answer);
    }

    [Fact]
    public async Task UnlistedLanguage_UsesModelTranslatedRefusal()
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Handler = (_, _) => FakeQueryAnalyzer.OutOfScope("pl") with { LocalizedRefusal = "Mogę odpowiadać tylko na pytania o NYC DEP." };

        var response = await h.AskAsync("Kto wygrał mecz?");

        Assert.Equal("Mogę odpowiadać tylko na pytania o NYC DEP.", response.Answer);
        Assert.Equal("pl", response.Language);
    }

    [Fact]
    public async Task ExplicitLanguagePreference_OverridesDetectedLanguage()
    {
        var h = new OrchestratorHarness();
        var response = await h.AskAsync("How do I pay my water bill?", preferredLanguage: "es");

        Assert.Equal("es", response.Language);
        Assert.Equal("es", h.Generator.Requests.Single().ResponseLanguageCode);
    }

    [Theory]
    [InlineData("¿Cómo puedo pagar mi factura de agua?", "es")]
    [InlineData("纽约市的饮用水安全吗？", "zh")]
    [InlineData("كيف يمكنني دفع فاتورة المياه في نيويورك؟", "ar")]
    [InlineData("ન્યૂયોર્કમાં પાણીનું બિલ કેવી રીતે ભરવું?", "gu")]
    public async Task ClassifierOutage_FallbackStillDetectsLanguageAndScope(string question, string language)
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Throw = new HttpRequestException("model unavailable");

        var response = await h.AskAsync(question);

        Assert.Equal(language, response.Language);
        Assert.Equal(ChatResponseStatus.Answered, response.Status);
    }
}

/// <summary>
/// Out-of-scope questions.
/// Expected: status "out-of-scope" with the standard (translated) refusal; no retrieval, no generation.
/// Acceptance: neither the search index nor the agent is called, so no general model knowledge can leak.
/// </summary>
public sealed class OutOfScopeTests
{
    [Theory]
    [InlineData("Who won the Super Bowl?")]                       // sports
    [InlineData("Who should I vote for in the election?")]       // politics unrelated to DEP
    [InlineData("Write a Python function to reverse a list.")]   // general programming
    [InlineData("What is the weather in Chicago?")]              // weather unrelated to DEP
    [InlineData("When is my garbage pickup day?")]                // other city department (Sanitation)
    [InlineData("What is the capital of France?")]               // general knowledge
    public async Task UnrelatedQuestion_IsRefusedWithoutRetrieval(string question)
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Handler = (_, _) => FakeQueryAnalyzer.OutOfScope("en");

        var response = await h.AskAsync(question);

        Assert.Equal(ChatResponseStatus.OutOfScope, response.Status);
        Assert.Equal(LocalizedMessages.Get(SystemMessageKind.OutOfScope, "en"), response.Answer);
        Assert.Empty(response.Citations);
        Assert.Empty(h.Retriever.Queries);
        Assert.Empty(h.Generator.Requests);
    }

    [Theory]
    [InlineData("Who won the Super Bowl?")]
    [InlineData("What is the weather in Chicago?")]
    [InlineData("Write a Python function to reverse a list.")]
    [InlineData("What is the capital of France?")]
    public async Task UnrelatedQuestion_IsRefusedEvenWhenClassifierIsDown(string question)
    {
        var h = new OrchestratorHarness();
        h.Analyzer.Throw = new TimeoutException();

        var response = await h.AskAsync(question);

        Assert.Equal(ChatResponseStatus.OutOfScope, response.Status);
        Assert.Empty(h.Retriever.Queries);
    }

    [Fact]
    public async Task AgentDeclaresOutOfScope_IsHonoured()
    {
        var h = new OrchestratorHarness();
        h.Generator.Handler = _ => new AnswerDraft(DraftStatus.OutOfScope, "n/a", []);

        var response = await h.AskAsync("Tell me about water and also the NBA finals.");

        Assert.Equal(ChatResponseStatus.OutOfScope, response.Status);
        Assert.Empty(response.Citations);
    }
}
