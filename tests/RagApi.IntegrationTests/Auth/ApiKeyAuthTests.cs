using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RagApi.Api.Auth;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Auth;

/// <summary>Autenticação por API key (FEAT-011): AC1/I26, I27, I28 e I29.</summary>
[Collection("api")]
public sealed class ApiKeyAuthTests(PostgresApiFixture fixture)
{
    private const string UnauthorizedTitle = "Chave de API ausente ou inválida. Envie-a no header X-API-Key.";
    private const string ForbiddenTitle = "A chave de API não tem permissão para esta operação.";

    private static readonly string AnyId = Guid.NewGuid().ToString();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, string> UnauthenticatedCases()
    {
        // Sem chave em todos os endpoints; as variações da credencial exercitam o handler, então bastam num endpoint.
        var data = new TheoryData<string, string, string>();
        foreach (var (method, path) in BusinessEndpoints)
        {
            data.Add(method, path, "none");
        }

        foreach (var credential in new[] { "empty", "unknown", "two-headers", "accept-text" })
        {
            data.Add("GET", "/documents", credential);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(UnauthenticatedCases))]
    public async Task Business_endpoints_without_a_valid_key_get_the_same_401(string method, string path, string credential)
    {
        using var client = fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        switch (credential)
        {
            case "empty":
                request.Headers.TryAddWithoutValidation(TestApiKeys.Header, "");
                break;
            case "unknown":
                request.Headers.Add(TestApiKeys.Header, "rag_chave-que-nao-existe");
                break;
            case "two-headers":
                request.Headers.Add(TestApiKeys.Header, [TestApiKeys.Full, TestApiKeys.Full]);
                break;
            case "accept-text":
                // Nenhum writer de ProblemDetails aceita text/plain: continua 401, não 500.
                request.Headers.Add("Accept", "text/plain");
                break;
        }

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Equal(UnauthorizedTitle, await TitleAsync(response));
    }

    [Fact]
    public async Task Only_health_and_openapi_endpoints_are_anonymous_and_the_rest_requires_a_key()
    {
        // D34: a fallback exige autenticação, então um endpoint sem política própria também fica fechado.
        var fallback = await fixture.Factory.Services.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync();
        Assert.NotNull(fallback);
        Assert.Contains(fallback.Requirements, requirement => requirement is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);

        var endpoints = fixture.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var anonymous = endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .ToHashSet();

        Assert.Subset(new HashSet<string?> { "/health/live", "/health/ready", "/openapi/{documentName}.json" }, anonymous);
        Assert.Contains("/health/live", anonymous);
        Assert.Contains("/health/ready", anonymous);
    }

    [Theory]
    [InlineData(TestApiKeys.ReadOnly, "POST", "/documents")]
    [InlineData(TestApiKeys.ReadOnly, "DELETE", "/documents/{id}")]
    [InlineData(TestApiKeys.WriteOnly, "POST", "/ask")]
    [InlineData(TestApiKeys.WriteOnly, "GET", "/documents")]
    [InlineData(TestApiKeys.WriteOnly, "GET", "/documents/{id}")]
    public async Task A_key_outside_the_endpoint_scope_gets_403(string key, string method, string path)
    {
        using var client = fixture.Factory.CreateApiClient(key);

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path.Replace("{id}", AnyId, StringComparison.Ordinal)), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ForbiddenTitle, await TitleAsync(response));
    }

    [Fact]
    public async Task Keys_never_reach_the_logs_and_the_key_id_does()
    {
        const string InvalidSentinel = "rag_SENTINELA-INVALIDA-3f8a-nao-pode-vazar";
        var logs = new CapturingLoggerProvider();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));

        using var valid = factory.CreateApiClient();
        using var invalid = factory.CreateApiClient(InvalidSentinel);
        using var ok = await valid.GetAsync("/documents", Ct);
        using var denied = await invalid.GetAsync("/documents", Ct);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains(logs.Entries, entry => Equals(entry.Scopes.GetValueOrDefault("ApiKeyId"), "test-full"));
        foreach (var secret in new[] { TestApiKeys.Full, InvalidSentinel, ApiKeyVerifier.HashOf(TestApiKeys.Full) })
        {
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(logs.Entries, entry =>
                entry.Fields.Values.Concat(entry.Scopes.Values).Any(value => value?.ToString()?.Contains(secret, StringComparison.OrdinalIgnoreCase) == true));
        }
    }

    [Fact]
    public void The_api_does_not_start_without_keys()
    {
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.PostConfigure<ApiKeyOptions>(options => options.ApiKeys = [])));

        var error = Assert.ThrowsAny<Exception>(() => factory.Services);
        Assert.Contains("Auth:ApiKeys", error.ToString(), StringComparison.Ordinal);
    }

    private static readonly (string Method, string Path)[] BusinessEndpoints =
    [
        ("POST", "/documents"),
        ("GET", "/documents"),
        ("GET", $"/documents/{AnyId}"),
        ("DELETE", $"/documents/{AnyId}"),
        ("POST", "/ask"),
    ];

    private static async Task<string?> TitleAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return problem.RootElement.GetProperty("title").GetString();
    }
}
