using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Testcontainers.PostgreSql;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>
/// Sobe um Postgres + pgvector real (mesma imagem do compose) e uma instância da API apontando para ele.
/// Compartilhado por todos os testes da coleção "api": um container por execução.
/// </summary>
public sealed class PostgresApiFixture : IAsyncLifetime
{
    // Mesmo digest do docker-compose.yml.
    private const string Image =
        "pgvector/pgvector:0.8.4-pg18@sha256:212765b63c1462883de295c4c415edcd22191b8d8d46853e86ad05d4b577a4cb";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(Image).Build();

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    /// <summary>Stub padrão (respostas válidas). Testes que contam chamadas registram o próprio stub.</summary>
    public EmbeddingStub Embeddings { get; } = new();

    public ChatStub Chat { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", _postgres.GetConnectionString());
            builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");

            // Provedor de IA: chave falsa (sentinela, sem valor real) e a API de embeddings trocada por um stub HTTP
            // atrás do cliente real. Nenhum teste sai para a rede.
            builder.UseSetting("Ai:Provider", "OpenAI");
            builder.UseSetting("Ai:ApiKey", EmbeddingStub.ApiKey);
            builder.UseSetting("Ai:RetryBaseDelayMilliseconds", "10");

            // Sem IP no TestServer, os testes dividem a partição "unknown": limites acima do total de requisições da
            // suíte. Os testes de rate limit usam factories próprias, com limites baixos e IPs distintos.
            builder.UseSetting("Rag:RateLimit:RequestsPerMinute", "10000");
            builder.UseSetting("Rag:RateLimit:AskPerMinute", "10000");
            builder.UseSetting("Rag:RateLimit:UploadsPerMinute", "10000");
            builder.ConfigureTestServices(services =>
            {
                TestApiKeys.Register(services);
                EmbeddingStub.Register(services, Embeddings);
                ChatStub.Register(services, Chat);
            });
        });

        // Força o startup (e as migrations) antes do primeiro teste.
        _ = Factory.Services;
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<PostgresApiFixture>;
