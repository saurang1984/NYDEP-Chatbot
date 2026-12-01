using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NYCDEPChatbot.Core.Models;
using NYCDEPChatbot.Tests.TestDoubles;

namespace NYCDEPChatbot.IntegrationTests;

/// <summary>
/// API contract tests. Each test documents the expected HTTP outcome; acceptance = exact status code and payload shape.
/// </summary>
public sealed class ChatApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_ReportsHealthyWithIndexCount()
    {
        var response = await factory.CreateClient().GetAsync("/api/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Healthy", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Chat_ReturnsAnsweredResponseWithCitationsAndCorrelationId()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/chat", new { message = "How can I pay my NYC water bill?" }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Correlation-Id"));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = json.RootElement;
        Assert.Equal("answered", root.GetProperty("status").GetString());
        Assert.Equal("en", root.GetProperty("language").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("conversationId").GetString()));
        Assert.Equal("https://www.nyc.gov/site/dep/pay-my-bills/how-to-pay.page", root.GetProperty("citations")[0].GetProperty("url").GetString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Chat_OutOfScope_SerializesKebabCaseStatus()
    {
        var client = factory.CreateClient();
        factory.Analyzer.Handler = (m, _) => m.Contains("Super Bowl") ? FakeQueryAnalyzer.OutOfScope("en") : FakeQueryAnalyzer.InScope("en", m);

        var response = await client.PostAsJsonAsync("/api/chat", new { message = "Who won the Super Bowl?" }, Ct);

        factory.Analyzer.Handler = null;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("out-of-scope", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, json.RootElement.GetProperty("citations").GetArrayLength());
    }

    [Theory]
    [InlineData("""{"message":""}""")]
    [InlineData("""{"message":"   "}""")]
    [InlineData("""{"message":"ok","conversationId":"../../x"}""")]
    [InlineData("""{"message":"ok","preferredLanguage":"<script>"}""")]
    public async Task Chat_InvalidInput_Returns400ValidationProblem(string body)
    {
        var response = await factory.CreateClient().PostAsync("/api/chat", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Chat_MessageOverLengthLimit_Returns400()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/chat", new { message = new string('a', 1001) }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Chat_MalformedJson_Returns400WithoutDetails()
    {
        var response = await factory.CreateClient().PostAsync("/api/chat", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("Exception", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task NewConversation_ReturnsIdentifier()
    {
        var response = await factory.CreateClient().PostAsync("/api/chat/new", null, Ct);
        var body = await response.Content.ReadFromJsonAsync<NewConversationResponse>(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Matches("^[a-f0-9]{32}$", body!.ConversationId);
    }

    [Fact]
    public async Task SearchFailure_Returns200WithErrorStatusAndNoInternalDetails()
    {
        using var isolated = new ApiFactory();
        isolated.Retriever.Throw = new InvalidOperationException("connection to https://secret.search.windows.net failed");

        var response = await isolated.CreateClient().PostAsJsonAsync("/api/chat", new { message = "How do I pay?" }, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"status\":\"error\"", text);
        Assert.DoesNotContain("secret.search", text);
    }

    [Fact]
    public async Task SearchUnavailable_HealthReportsUnhealthy()
    {
        using var isolated = new ApiFactory();
        isolated.IndexWriter.Throw = new HttpRequestException("down");

        var response = await isolated.CreateClient().GetAsync("/api/health", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("down", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task FoundryUnavailable_DeepHealthUnhealthy_ButLivenessStaysUp()
    {
        using var isolated = new ApiFactory();
        isolated.AiHealth.Throw = new HttpRequestException("foundry 403 secret");
        var client = isolated.CreateClient();

        var deep = await client.GetAsync("/api/health", Ct);
        var live = await client.GetAsync("/api/health/live", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, deep.StatusCode);
        var body = await deep.Content.ReadAsStringAsync(Ct);
        Assert.Contains("foundry-agent", body);
        Assert.DoesNotContain("secret", body);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }
}

public sealed class AdminApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client(string? user = null, string? roles = null)
    {
        var client = factory.CreateClient();
        if (user is not null)
        {
            client.DefaultRequestHeaders.Add("X-Test-User", user);
        }

        if (roles is not null)
        {
            client.DefaultRequestHeaders.Add("X-Test-Roles", roles);
        }

        return client;
    }

    [Theory]
    [InlineData("GET", "/api/admin/ingestion/status")]
    [InlineData("POST", "/api/admin/ingestion/refresh")]
    [InlineData("POST", "/api/admin/agent/provision")]
    public async Task Anonymous_Returns401(string method, string path)
    {
        var response = await Client().SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/admin/ingestion/status")]
    [InlineData("POST", "/api/admin/ingestion/refresh")]
    public async Task AuthenticatedWithoutAdminRole_Returns403(string method, string path)
    {
        var response = await Client("user@contoso.com", "Reader").SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Admin_CanReadStatus()
    {
        var response = await Client("admin@contoso.com", "Ingestion.Admin").GetAsync("/api/admin/ingestion/status", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(42, json.RootElement.GetProperty("indexedChunkCount").GetInt64());
    }

    [Fact]
    public async Task Admin_RefreshStartsRun_AndConcurrentRefreshIsRejected()
    {
        using var isolated = new ApiFactory();
        isolated.Crawler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = isolated.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "admin@contoso.com");
        client.DefaultRequestHeaders.Add("X-Test-Roles", "Ingestion.Admin");

        var first = await client.PostAsync("/api/admin/ingestion/refresh", null, Ct);
        var second = await client.PostAsync("/api/admin/ingestion/refresh", null, Ct);
        isolated.Crawler.Gate.SetResult();

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }
}

public sealed class RateLimitTests(RateLimitedApiFactory factory) : IClassFixture<RateLimitedApiFactory>
{
    [Fact]
    public async Task ExceedingPerClientLimit_Returns429WithRetryAfter()
    {
        var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        HttpResponseMessage? last = null;
        for (var i = 0; i < 4; i++)
        {
            last = await client.PostAsJsonAsync("/api/chat", new { message = "How do I pay my water bill?" }, ct);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.True(last.Headers.RetryAfter is not null || last.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task HealthEndpoint_IsNotRateLimited()
    {
        var client = factory.CreateClient();
        for (var i = 0; i < 6; i++)
        {
            var response = await client.GetAsync("/api/health", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
