using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RagApi.Api.Endpoints;
using RagApi.Application.Abstractions;
using RagApi.Infrastructure.Persistence;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Documents;

/// <summary>Ingestão ponta a ponta (FEAT-006): chunking, embeddings pelo cliente real contra um stub HTTP e gravação.</summary>
[Collection("api")]
public sealed class IngestionTests(PostgresApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Valid_upload_returns_201_and_persists_chunks_with_vectors()
    {
        var pdf = TestPdfs.Build($"Contrato de locacao {Guid.NewGuid()}", "Anexo com valores e prazos.");
        using var client = fixture.Factory.CreateApiClient();

        using var response = await client.PostAsync("/documents", Form(("contrato.pdf", pdf)), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<DocumentResponse>(Ct);
        Assert.NotNull(body);
        Assert.Equal($"/documents/{body.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal(("contrato.pdf", 2, 2), (body.FileName, body.PageCount, body.ChunkCount));

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RagDbContext>();
        var chunks = await db.Chunks.Where(c => c.DocumentId == body.Id).OrderBy(c => c.ChunkIndex).ToListAsync(Ct);
        Assert.Equal([1, 2], chunks.Select(c => c.PageNumber));
        Assert.Equal([0, 1], chunks.Select(c => c.ChunkIndex));
        // Cada chunk guarda o vetor do próprio texto (o stub é determinístico por texto).
        Assert.All(chunks, c => Assert.Equal(EmbeddingStub.VectorFor(c.Content, 1536), c.Embedding.ToArray()));

        using var fetched = await client.GetAsync(response.Headers.Location, Ct);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal(body.Id, (await fetched.Content.ReadFromJsonAsync<DocumentResponse>(Ct))!.Id);
    }

    [Fact]
    public async Task Embeddings_are_requested_in_batches_of_the_configured_size()
    {
        var stub = new EmbeddingStub();
        await using var factory = Factory(stub, ("Ai:EmbeddingBatchSize", "4"), ("Rag:Chunking:ChunkTokens", "100"), ("Rag:Chunking:OverlapTokens", "0"));
        using var client = factory.CreateApiClient();

        using var response = await client.PostAsync("/documents", Form(("longo.pdf", LongPdf(pages: 5))), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<DocumentResponse>(Ct);
        var batches = stub.Calls.Select(call => call.Inputs).ToList();
        Assert.True(body!.ChunkCount > 8, $"Só {body.ChunkCount} chunks: o teste precisa de mais de 2 lotes.");
        Assert.Equal(body.ChunkCount, batches.Sum());
        Assert.All(batches[..^1], size => Assert.Equal(4, size));
        Assert.InRange(batches[^1], 1, 4);
    }

    public static TheoryData<string, int> ProviderFailures => new()
    {
        { "server-error", 503 },
        { "attempt-timeout", 504 },
        { "wrong-dimension", 503 },
        { "upload-timeout", 504 },
        { "out-of-order", 503 },
        { "invalid-json", 503 },
    };

    [Theory]
    [MemberData(nameof(ProviderFailures))]
    public async Task Provider_failures_map_to_503_or_504_and_persist_nothing(string scenario, int expectedStatus)
    {
        var stub = scenario switch
        {
            "server-error" => new EmbeddingStub { Script = (_, _) => Respond(HttpStatusCode.InternalServerError) },
            "wrong-dimension" => new EmbeddingStub { Dimensions = 10 },
            "out-of-order" => new EmbeddingStub { ReverseIndices = true },
            "invalid-json" => new EmbeddingStub { Script = (_, _) => EmbeddingStub.Raw(HttpStatusCode.OK, "{\"data\": [nao-e-json") },
            _ => new EmbeddingStub { Script = Hang },
        };
        (string, string)[] settings = scenario switch
        {
            "attempt-timeout" => [("Ai:AttemptTimeoutSeconds", "1"), ("Ai:TotalTimeoutSeconds", "3"), ("Ai:MaxRetries", "1")],
            "upload-timeout" => [("Rag:Upload:RequestTimeoutSeconds", "5"), ("Ai:AttemptTimeoutSeconds", "60"), ("Ai:TotalTimeoutSeconds", "120")],
            _ => [],
        };
        await using var factory = Factory(stub, settings);
        using var client = factory.CreateApiClient();
        // Dois chunks no mesmo lote: com um só, índice invertido seria igual ao original.
        var pdf = TestPdfs.Build($"Primeira {Guid.NewGuid()}", "Segunda pagina");

        using var response = await client.PostAsync("/documents", Form(("falha.pdf", pdf)), Ct);

        Assert.Equal(expectedStatus, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(await FindAsync(factory, pdf));
    }

    [Fact]
    public async Task Transient_failure_is_retried_and_persistent_failure_stops_after_three_calls()
    {
        var flaky = new EmbeddingStub { Script = (call, _) => call == 0 ? Respond(HttpStatusCode.ServiceUnavailable) : NoScript() };
        var down = new EmbeddingStub { Script = (_, _) => Respond(HttpStatusCode.ServiceUnavailable) };
        await using var flakyFactory = Factory(flaky);
        await using var downFactory = Factory(down);
        var downPdf = TestPdfs.Unique();

        using var recovered = await flakyFactory.CreateApiClient().PostAsync("/documents", Form(("a.pdf", TestPdfs.Unique())), Ct);
        using var failed = await downFactory.CreateApiClient().PostAsync("/documents", Form(("b.pdf", downPdf)), Ct);

        Assert.Equal(HttpStatusCode.Created, recovered.StatusCode);
        Assert.Equal(2, flaky.Calls.Count);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(3, down.Calls.Count);
        Assert.Null(await FindAsync(downFactory, downPdf));
    }

    [Fact]
    public async Task Open_circuit_rejects_without_calling_the_provider()
    {
        var down = new EmbeddingStub { Script = (_, _) => Respond(HttpStatusCode.ServiceUnavailable) };
        await using var factory = Factory(down);
        using var client = factory.CreateApiClient();
        var statuses = new List<HttpStatusCode>();
        var callsPerUpload = new List<int>();

        for (var i = 0; i < 3; i++)
        {
            var before = down.Calls.Count;
            using var response = await client.PostAsync("/documents", Form(($"{i}.pdf", TestPdfs.Unique())), Ct);
            statuses.Add(response.StatusCode);
            callsPerUpload.Add(down.Calls.Count - before);
        }

        // MinimumThroughput 5: o 1º upload faz 3 tentativas, o 2º abre o circuito na 5ª, o 3º nem chega ao provedor.
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.ServiceUnavailable, status));
        Assert.Equal([3, 2, 0], callsPerUpload);
    }

    [Fact]
    public async Task Duplicate_upload_returns_409_without_calling_the_provider()
    {
        var stub = new EmbeddingStub();
        await using var factory = Factory(stub);
        using var client = factory.CreateApiClient();
        var pdf = TestPdfs.Unique();

        using var first = await client.PostAsync("/documents", Form(("a.pdf", pdf)), Ct);
        var callsAfterFirst = stub.Calls.Count;
        using var second = await client.PostAsync("/documents", Form(("b.pdf", pdf)), Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<DocumentResponse>(Ct);
        using var problem = await JsonDocument.ParseAsync(await second.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        Assert.Equal(created!.Id.ToString(), problem.RootElement.GetProperty("documentId").GetString());
        Assert.Equal(callsAfterFirst, stub.Calls.Count);
    }

    [Fact]
    public async Task Too_many_chunks_is_rejected_before_any_embedding_call()
    {
        var stub = new EmbeddingStub();
        await using var factory = Factory(stub, ("Rag:Upload:MaxChunksPerDocument", "1"), ("Rag:Chunking:ChunkTokens", "100"), ("Rag:Chunking:OverlapTokens", "0"));
        var pdf = LongPdf(pages: 2);

        using var response = await factory.CreateApiClient().PostAsync("/documents", Form(("grande.pdf", pdf)), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(stub.Calls);
        Assert.Null(await FindAsync(factory, pdf));
    }

    [Fact]
    public async Task Documents_can_be_listed_and_deleted()
    {
        using var client = fixture.Factory.CreateApiClient();
        using var upload = await client.PostAsync("/documents", Form(("lista.pdf", TestPdfs.Unique())), Ct);
        var created = await upload.Content.ReadFromJsonAsync<DocumentResponse>(Ct);

        var listed = await client.GetFromJsonAsync<List<DocumentResponse>>("/documents", Ct);
        using var deleted = await client.DeleteAsync($"/documents/{created!.Id}", Ct);
        using var deletedAgain = await client.DeleteAsync($"/documents/{created.Id}", Ct);
        var listedAfter = await client.GetFromJsonAsync<List<DocumentResponse>>("/documents", Ct);

        Assert.Contains(listed!, d => d.Id == created.Id && d.FileName == "lista.pdf" && d.ChunkCount == created.ChunkCount);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deletedAgain.StatusCode);
        Assert.DoesNotContain(listedAfter!, d => d.Id == created.Id);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<RagDbContext>().Chunks.AnyAsync(c => c.DocumentId == created.Id, Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Provider_error_body_and_api_key_never_reach_responses_or_logs(HttpStatusCode providerStatus)
    {
        const string Sentinel = "SENTINELA-ERRO-PROVEDOR-41B7";
        var stub = new EmbeddingStub
        {
            Script = (_, _) => Task.FromResult<HttpResponseMessage?>(EmbeddingStub.Json(
                providerStatus,
                $$$"""{"error":{"message":"Incorrect API key {{{EmbeddingStub.ApiKey}}} {{{Sentinel}}}","type":"invalid_request_error"}}""")),
        };
        var logs = new CapturingLoggerProvider();
        await using var factory = Factory(stub).WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));

        using var response = await factory.CreateApiClient().PostAsync("/documents", Form(("chave.pdf", TestPdfs.Unique())), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotEmpty(logs.Lines);
        foreach (var secret in new[] { Sentinel, EmbeddingStub.ApiKey })
        {
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Azure_uses_the_v1_endpoint_with_bearer_key_and_no_api_version()
    {
        var stub = new EmbeddingStub();
        await using var factory = Factory(stub, ("Ai:Provider", "AzureOpenAI"), ("Ai:Endpoint", "https://exemplo.openai.azure.com"), ("Ai:EmbeddingModel", "embeddings-deploy"));

        using var response = await factory.CreateApiClient().PostAsync("/documents", Form(("azure.pdf", TestPdfs.Unique())), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var call = Assert.Single(stub.Calls);
        Assert.Equal("https://exemplo.openai.azure.com/openai/v1/embeddings", call.Uri.GetLeftPart(UriPartial.Path));
        Assert.DoesNotContain("api-version", call.Uri.Query, StringComparison.Ordinal);
        Assert.Equal($"Bearer {EmbeddingStub.ApiKey}", call.Authorization);
    }

    private WebApplicationFactory<Program> Factory(EmbeddingStub stub, params (string Key, string Value)[] settings) =>
        fixture.Factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services => EmbeddingStub.Register(services, stub));
        });

    private static async Task<Guid?> FindAsync(WebApplicationFactory<Program> factory, byte[] pdf)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDocumentRepository>()
            .FindIdBySha256Async(Convert.ToHexStringLower(SHA256.HashData(pdf)), Ct);
    }

    private static byte[] LongPdf(int pages) =>
        TestPdfs.Build(Enumerable.Range(1, pages)
            .Select(page => $"{Guid.NewGuid()} " + string.Join(' ', Enumerable.Range(0, 120).Select(i => string.Create(CultureInfo.InvariantCulture, $"clausula{page}x{i}"))))
            .ToArray());

    private static Task<HttpResponseMessage?> Respond(HttpStatusCode status) =>
        Task.FromResult<HttpResponseMessage?>(EmbeddingStub.Json(status, """{"error":{"message":"falha simulada"}}"""));

    private static Task<HttpResponseMessage?> NoScript() => Task.FromResult<HttpResponseMessage?>(null);

    private static async Task<HttpResponseMessage?> Hang(int call, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return null;
    }

    private static MultipartFormDataContent Form(params (string FileName, byte[] Bytes)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (fileName, bytes) in files)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(part, "file", fileName);
        }

        return form;
    }
}
