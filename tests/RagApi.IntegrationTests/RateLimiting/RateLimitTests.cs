using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.RateLimiting;

/// <summary>
/// Rate limit por cliente (FEAT-008): AC-R1, AC-R2, AC-R3 (I10) e a proteção contra o atalho do framework. Desde a
/// FEAT-011 (I31), o cliente autenticado é a chave; os testes de IP rodam sem chave (401 até o limite, depois 429).
/// </summary>
[Collection("api")]
public sealed class RateLimitTests(PostgresApiFixture fixture)
{
    private const string AiTitle = "Limite de requisições de IA atingido para este cliente. Tente novamente mais tarde.";
    private const string GeneralTitle = "Muitas requisições deste cliente. Tente novamente mais tarde.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ask_beyond_the_per_key_limit_gets_429_with_retry_after_and_other_keys_on_the_same_ip_pass()
    {
        await using var factory = Factory(("Rag:RateLimit:AskPerMinute", "2"));
        using var client = factory.CreateApiClient();
        using var otherKey = factory.CreateApiClient(TestApiKeys.ReadOnly);

        for (var i = 0; i < 2; i++)
        {
            using var ok = await AskAsync(client, "198.51.100.10");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var rejected = await AskAsync(client, "198.51.100.10");
        await AssertRejectedAsync(rejected, AiTitle);

        // Mesmo IP, outra chave: bucket próprio (I31).
        using var otherClient = await AskAsync(otherKey, "198.51.100.10");
        Assert.Equal(HttpStatusCode.OK, otherClient.StatusCode);
    }

    [Fact]
    public async Task Upload_beyond_the_per_client_limit_gets_429()
    {
        await using var factory = Factory(("Rag:RateLimit:UploadsPerMinute", "1"));
        using var client = factory.CreateApiClient();

        using var first = await client.SendAsync(TestClientIp.Request(HttpMethod.Post, "/documents", "198.51.100.20", Pdf()), Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var rejected = await client.SendAsync(TestClientIp.Request(HttpMethod.Post, "/documents", "198.51.100.20", Pdf()), Ct);
        await AssertRejectedAsync(rejected, AiTitle);
    }

    [Fact]
    public async Task Other_endpoints_have_the_general_limit_and_only_liveness_is_exempt()
    {
        await using var factory = Factory(General(2));
        using var client = factory.CreateApiClient();

        for (var i = 0; i < 2; i++)
        {
            using var ok = await client.SendAsync(TestClientIp.Request(HttpMethod.Get, "/documents", "198.51.100.30"), Ct);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var rejected = await client.SendAsync(TestClientIp.Request(HttpMethod.Delete, $"/documents/{Guid.NewGuid()}", "198.51.100.30"), Ct);
        await AssertRejectedAsync(rejected, GeneralTitle);

        for (var i = 0; i < 5; i++)
        {
            using var health = await client.SendAsync(TestClientIp.Request(HttpMethod.Get, "/health/live", "198.51.100.30"), Ct);
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        // O ready consulta o banco: fica no limite geral.
        using var ready = await client.SendAsync(TestClientIp.Request(HttpMethod.Get, "/health/ready", "198.51.100.30"), Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, ready.StatusCode);
    }

    [Fact]
    public async Task Forged_forwarded_for_is_ignored_without_a_trusted_proxy_and_invalid_keys_are_limited_by_ip()
    {
        await using var factory = Factory(General(1));

        // Chave inválida não autentica: a partição é o IP, o que freia força bruta de chaves (I31).
        using var client = factory.CreateApiClient("rag_chave-inventada-pelo-atacante");

        using var first = await client.SendAsync(TestClientIp.Request(HttpMethod.Get, "/documents", "198.51.100.40"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);

        var forged = TestClientIp.Request(HttpMethod.Get, "/documents", "198.51.100.40");
        forged.Headers.Add("X-Forwarded-For", "203.0.113.99");
        using var rejected = await client.SendAsync(forged, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    }

    [Fact]
    public async Task Forwarded_for_is_honored_only_from_the_trusted_proxy()
    {
        await using var factory = Factory([.. General(1), ("Network:KnownProxies:0", "10.20.0.1")]);

        // Sem chave: a partição é o IP. Dentro do limite a resposta é 401; acima, 429.
        using var client = factory.CreateClient();

        // Pelo proxy confiável: cada cliente real tem a própria partição.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ViaAsync(client, "10.20.0.1", "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ViaAsync(client, "10.20.0.1", "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ViaAsync(client, "10.20.0.1", "203.0.113.2")).StatusCode);

        // Conexão direta de outra origem: o header é ignorado e vale o IP da conexão.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ViaAsync(client, "10.20.0.9", "203.0.113.3")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ViaAsync(client, "10.20.0.9", "203.0.113.4")).StatusCode);
    }

    [Fact]
    public void Framework_forwarded_headers_switch_is_refused_at_startup()
    {
        using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.UseSetting("FORWARDEDHEADERS_ENABLED", "true"));

        var error = Assert.ThrowsAny<Exception>(() => factory.Services);
        Assert.Contains("ASPNETCORE_FORWARDEDHEADERS_ENABLED", error.ToString(), StringComparison.Ordinal);
    }

    private WebApplicationFactory<Program> Factory(params (string Key, string Value)[] settings) =>
        fixture.Factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                TestClientIp.Register(services);
                EmbeddingStub.Register(services, new EmbeddingStub());
                ChatStub.Register(services, new ChatStub());
            });
        });

    /// <summary>Limite geral baixo; os de IA não podem passar dele (validado no startup).</summary>
    private static (string, string)[] General(int perMinute) =>
    [
        ("Rag:RateLimit:RequestsPerMinute", $"{perMinute}"),
        ("Rag:RateLimit:AskPerMinute", $"{perMinute}"),
        ("Rag:RateLimit:UploadsPerMinute", $"{perMinute}"),
    ];

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, string ip) =>
        client.SendAsync(
            TestClientIp.Request(
                HttpMethod.Post, "/ask", ip, new StringContent("""{"question":"Pergunta sem relacao?"}""", Encoding.UTF8, "application/json")),
            Ct);

    private static async Task<HttpResponseMessage> ViaAsync(HttpClient client, string connectionIp, string forwardedFor)
    {
        var request = TestClientIp.Request(HttpMethod.Get, "/documents", connectionIp);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await client.SendAsync(request, Ct);
    }

    private static MultipartFormDataContent Pdf()
    {
        var part = new ByteArrayContent(TestPdfs.Build($"Documento do limite {Guid.NewGuid()}"));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return new MultipartFormDataContent { { part, "file", "limite.pdf" } };
    }

    private static async Task AssertRejectedAsync(HttpResponseMessage response, string title)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.InRange(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 1, 60);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(title, problem.RootElement.GetProperty("title").GetString());
    }
}
