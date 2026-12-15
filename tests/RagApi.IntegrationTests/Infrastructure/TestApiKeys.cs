using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RagApi.Api.Auth;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>
/// Chaves de teste (sentinelas, sem valor real). Substituem a lista inteira de chaves: o factory roda em Development e,
/// por índice, as chaves do user-secrets do desenvolvedor se misturariam às de teste.
/// </summary>
public static class TestApiKeys
{
    public const string Full = "rag_teste-SENTINELA-FULL-7d1f-nao-e-real";
    public const string ReadOnly = "rag_teste-SENTINELA-READ-4b2a-nao-e-real";
    public const string WriteOnly = "rag_teste-SENTINELA-WRITE-9e0c-nao-e-real";

    public static void Register(IServiceCollection services) =>
        services.PostConfigure<ApiKeyOptions>(options => options.ApiKeys =
        [
            Entry("test-full", Full, ApiKeyScopes.Read, ApiKeyScopes.Write),
            Entry("test-read", ReadOnly, ApiKeyScopes.Read),
            Entry("test-write", WriteOnly, ApiKeyScopes.Write),
        ]);

    /// <summary>Cliente que manda a chave em toda requisição.</summary>
    public static HttpClient CreateApiClient(this WebApplicationFactory<Program> factory, string key = Full)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Header, key);
        return client;
    }

    public const string Header = "X-API-Key";

    private static ApiKeyEntry Entry(string id, string key, params string[] scopes) =>
        new() { Id = id, Hash = ApiKeyVerifier.HashOf(key), Scopes = [.. scopes] };
}
