using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RagApi.Api.Endpoints;
using RagApi.Application.Abstractions;
using RagApi.Application.Domain;
using RagApi.Application.Ingestion;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Documents;

[Collection("api")]
public sealed class UploadDocumentTests(PostgresApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Already_stored_pdf_returns_409_with_existing_id_before_extraction()
    {
        var pdf = TestPdfs.Unique();
        var existing = Document.Create("original.pdf", Sha256(pdf), pageCount: 1, chunkCount: 1, DateTimeOffset.UtcNow);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var chunk = Chunk.Create(existing.Id, 1, 0, "trecho", 1, TestData.Axis(30));
            await scope.ServiceProvider.GetRequiredService<IDocumentRepository>().AddAsync(existing, [chunk], Ct);
        }

        using var client = fixture.Factory.CreateApiClient();
        using var response = await client.PostAsync("/documents", Form(("copia.pdf", pdf)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = await ReadProblemAsync(response);
        Assert.Equal(existing.Id.ToString(), problem.RootElement.GetProperty("documentId").GetString());
    }

    [Fact]
    public async Task Pdf_without_extractable_text_returns_422()
    {
        var pdf = TestPdfs.Build("", "");
        var calls = fixture.Embeddings.Calls.Count;
        using var client = fixture.Factory.CreateApiClient();

        using var response = await client.PostAsync("/documents", Form(("escaneado.pdf", pdf)), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(calls, fixture.Embeddings.Calls.Count);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IDocumentRepository>()
            .FindIdBySha256Async(Convert.ToHexStringLower(SHA256.HashData(pdf)), Ct));
    }

    public static TheoryData<string, int> InvalidUploads => new()
    {
        { "not-multipart", 415 },
        { "two-files", 400 },
        { "no-file", 400 },
        { "empty-file", 400 },
        { "not-a-pdf", 415 },
        { "malformed", 400 },
        { "encrypted", 400 },
    };

    [Theory]
    [MemberData(nameof(InvalidUploads))]
    public async Task Invalid_uploads_are_rejected_with_problem_details(string scenario, int expectedStatus)
    {
        HttpContent content = scenario switch
        {
            "not-multipart" => new ByteArrayContent(TestPdfs.Unique()) { Headers = { ContentType = new MediaTypeHeaderValue("application/pdf") } },
            "two-files" => Form(("a.pdf", TestPdfs.Unique()), ("b.pdf", TestPdfs.Unique())),
            "no-file" => new MultipartFormDataContent { { new StringContent("x"), "campo" } },
            "empty-file" => Form(("vazio.pdf", [])),
            "not-a-pdf" => Form(("foto.pdf", "\x89PNG\r\n\x1a\n"u8.ToArray())),
            "malformed" => Form(("quebrado.pdf", TestPdfs.Malformed(Guid.NewGuid().ToString()))),
            "encrypted" => Form(("cifrado.pdf", TestPdfs.Encrypted)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        using var client = fixture.Factory.CreateApiClient();
        using var response = await client.PostAsync("/documents", content, Ct);

        Assert.Equal(expectedStatus, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Limits_reject_oversized_file_too_many_pages_and_too_much_text()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Rag:Upload:MaxFileSizeMb", "1");
            builder.UseSetting("Rag:Upload:MaxPages", "2");
            builder.UseSetting("Rag:Upload:MaxExtractedChars", "60");
        });
        using var client = factory.CreateApiClient();

        // ~1,2 MB contra 1 MB. O TestServer não aplica o RequestSizeLimit do Kestrel: aqui quem barra é o
        // leitor multipart; a camada do Kestrel é verificada no smoke do compose.
        var oversized = new byte[1_200_000];
        "%PDF-"u8.CopyTo(oversized);
        using var tooBig = await client.PostAsync("/documents", Form(("grande.pdf", oversized)), Ct);

        using var tooManyPages = await client.PostAsync(
            "/documents", Form(("paginas.pdf", TestPdfs.Build($"a {Guid.NewGuid()}", "b", "c"))), Ct);

        using var tooMuchText = await client.PostAsync(
            "/documents", Form(("texto.pdf", TestPdfs.Build($"{new string('x', 80)} {Guid.NewGuid()}"))), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooManyPages.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMuchText.StatusCode);
    }

    [Fact]
    public async Task Uploads_above_concurrency_limit_get_429_without_queueing()
    {
        var extractor = new BlockingExtractor();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IPdfTextExtractor>(extractor)));
        using var client = factory.CreateApiClient();

        // Duas requisições ocupam os 2 slots e ficam presas dentro do extrator.
        var first = client.PostAsync("/documents", Form(("1.pdf", TestPdfs.Unique())), Ct);
        var second = client.PostAsync("/documents", Form(("2.pdf", TestPdfs.Unique())), Ct);
        HttpResponseMessage third;
        try
        {
            Assert.True(await extractor.WaitForEntriesAsync(2, Ct), "As duas primeiras requisições não chegaram ao extrator.");
            third = await client.PostAsync("/documents", Form(("3.pdf", TestPdfs.Unique())), Ct);
        }
        finally
        {
            extractor.Release();
        }

        using var thirdResponse = third;
        using var firstResponse = await first;
        using var secondResponse = await second;

        Assert.Equal(HttpStatusCode.TooManyRequests, thirdResponse.StatusCode);
        Assert.Equal("application/problem+json", thirdResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondResponse.StatusCode);
    }

    [Fact]
    public async Task Document_content_never_reaches_responses_or_logs()
    {
        const string Sentinel = "SENTINELA-CONFIDENCIAL-7F3A";
        var logs = new CapturingLoggerProvider();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
        using var client = factory.CreateApiClient();

        using var valid = await client.PostAsync(
            "/documents", Form(("ok.pdf", TestPdfs.Build($"{Sentinel} {Guid.NewGuid()}"))), Ct);
        using var broken = await client.PostAsync(
            "/documents", Form(("ruim.pdf", TestPdfs.Malformed($"{Sentinel} {Guid.NewGuid()}"))), Ct);

        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.DoesNotContain(Sentinel, await valid.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, await broken.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.NotEmpty(logs.Lines);
        Assert.DoesNotContain(logs.Lines, line => line.Contains(Sentinel, StringComparison.Ordinal));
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

    private static async Task<JsonDocument> ReadProblemAsync(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Extrator falso que segura as requisições até o teste liberar.</summary>
    private sealed class BlockingExtractor : IPdfTextExtractor
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _entered = new(0);

        public async Task<ExtractedPdf> ExtractAsync(
            ReadOnlyMemory<byte> pdf, PdfExtractionLimits limits, CancellationToken cancellationToken)
        {
            _entered.Release();
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            return new ExtractedPdf([new ExtractedPage(1, "texto")]);
        }

        public async Task<bool> WaitForEntriesAsync(int count, CancellationToken cancellationToken)
        {
            for (var i = 0; i < count; i++)
            {
                if (!await _entered.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
                {
                    return false;
                }
            }

            return true;
        }

        public void Release() => _release.TrySetResult();
    }
}
