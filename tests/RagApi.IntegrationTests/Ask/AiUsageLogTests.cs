using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Ask;

/// <summary>AC-O1/O2/O3 da FEAT-008: um evento por chamada de IA, com tokens, custo, resultado e correlação, sem conteúdo (I7).</summary>
[Collection("api")]
public sealed class AiUsageLogTests(PostgresApiFixture fixture)
{
    private const string Category = "RagApi.Ai.Usage";
    private const string Sentinel = "SENTINELA-USO-IA-6B2E";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_ai_call_logs_tokens_cost_and_outcome_without_content()
    {
        var chat = new ChatStub();
        var (factory, logs) = Factory(chat);
        await using var _ = factory;
        using var client = factory.CreateApiClient();

        var part = new ByteArrayContent(TestPdfs.Build($"O temaplaneta {Sentinel} gira devagar."));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var upload = await client.PostAsync("/documents", new MultipartFormDataContent { { part, "file", "uso.pdf" } }, Ct);
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);

        using var ask = await client.PostAsync("/ask", Question($"Como gira o temaplaneta {Sentinel}?"), Ct);
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);

        var usage = logs.Entries.Where(e => e.Category == Category).ToList();
        Assert.Equal(["embedding", "embedding", "chat"], usage.Select(e => e.Fields["Operation"]));
        Assert.All(usage, e => Assert.Equal("ok", e.Fields["Outcome"]));
        Assert.All(usage, e => Assert.True(e.Scopes.ContainsKey("RequestId")));

        // Embedding: o stub informa 1 token por texto; o chat informa 10/5 (US$ 0,15 e 0,60 por milhão).
        Assert.Equal("text-embedding-3-small", usage[1].Fields["Model"]);
        Assert.Equal(1L, usage[1].Fields["InputTokens"]);
        Assert.Equal(0.00000002m, usage[1].Fields["EstimatedCostUsd"]);
        Assert.Equal("gpt-4o-mini", usage[2].Fields["Model"]);
        Assert.Equal((10L, 5L, 0.0000045m), ((long?)usage[2].Fields["InputTokens"], (long?)usage[2].Fields["OutputTokens"], (decimal?)usage[2].Fields["EstimatedCostUsd"]));

        Assert.DoesNotContain(logs.Lines, line => line.Contains(Sentinel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_chat_call_is_logged_with_outcome_and_no_tokens()
    {
        var chat = new ChatStub
        {
            Script = (_, _, _) => Task.FromResult<HttpResponseMessage?>(
                EmbeddingStub.Json(HttpStatusCode.InternalServerError, $$$"""{"error":{"message":"{{{Sentinel}}}"}}""")),
        };
        var (factory, logs) = Factory(chat);
        await using var _ = factory;
        using var client = factory.CreateApiClient();
        var part = new ByteArrayContent(TestPdfs.Build("O temaoceano tem ondas."));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var upload = await client.PostAsync("/documents", new MultipartFormDataContent { { part, "file", "falha.pdf" } }, Ct);

        using var ask = await client.PostAsync("/ask", Question("Como e o temaoceano?"), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ask.StatusCode);
        var failed = Assert.Single(logs.Entries, e => e.Category == Category && Equals(e.Fields["Operation"], "chat"));
        Assert.Equal("unavailable", failed.Fields["Outcome"]);
        Assert.Null(failed.Fields["InputTokens"]);
        Assert.Null(failed.Fields["EstimatedCostUsd"]);
        Assert.DoesNotContain(logs.Lines, line => line.Contains(Sentinel, StringComparison.Ordinal));
    }

    private (Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory, CapturingLoggerProvider Logs) Factory(ChatStub chat)
    {
        var logs = new CapturingLoggerProvider();
        var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
            builder.ConfigureTestServices(services =>
            {
                EmbeddingStub.Register(services, new EmbeddingStub());
                ChatStub.Register(services, chat);
            });
        });
        return (factory, logs);
    }

    private static StringContent Question(string question) =>
        new(System.Text.Json.JsonSerializer.Serialize(new { question }), Encoding.UTF8, "application/json");
}
