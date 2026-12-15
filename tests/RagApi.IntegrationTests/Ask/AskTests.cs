using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using RagApi.Api.Endpoints;
using RagApi.Application.Query;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Ask;

/// <summary>
/// Consulta ponta a ponta (FEAT-007): stubs HTTP atrás dos clientes reais de embedding e chat. Cada teste usa a
/// própria palavra-tema, para o corpus compartilhado da collection não interferir na similaridade.
/// </summary>
[Collection("api")]
public sealed class AskTests(PostgresApiFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Question_about_a_document_is_answered_with_the_right_source()
    {
        var chat = new ChatStub();
        await using var factory = Factory(chat: chat);
        using var client = factory.CreateApiClient();
        var created = await UploadAsync(client, "relatorio.pdf", "Pagina de abertura sem assunto.", "A temaorquidea floresce no inverno.");

        var response = await AskAsync(client, "Quando a temaorquidea floresce?");

        Assert.True(response.Answered);
        Assert.Equal("Resposta de teste baseada no trecho.", response.Answer);
        var source = Assert.Single(response.Sources);
        Assert.Equal((created.Id, "relatorio.pdf", 2), (source.DocumentId, source.FileName, source.PageNumber));
        Assert.Contains("temaorquidea floresce", source.Excerpt, StringComparison.Ordinal);
        Assert.InRange(source.Score, 0.9, 1.0);

        // O que foi ao modelo: schema strict com só os rótulos enviados, sem tools, sem nome de arquivo, com limites.
        var request = Assert.Single(chat.Requests);
        Assert.True(request["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>());
        Assert.Equal(["S1"], ChatStub.LabelsOf(request));
        Assert.Null(request["tools"]);
        Assert.Equal(0, request["temperature"]!.GetValue<double>());
        Assert.Equal(800, (request["max_completion_tokens"] ?? request["max_tokens"])!.GetValue<int>());
        Assert.DoesNotContain("relatorio.pdf", request.ToJsonString(), StringComparison.Ordinal);
    }

    public static TheoryData<string> InvalidQuestions => new() { "missing", "empty", "blank", "control-only", "too-long", "not-json", "huge-body" };

    [Theory]
    [MemberData(nameof(InvalidQuestions))]
    public async Task Invalid_question_is_rejected_without_calling_ai(string scenario)
    {
        var embeddings = new EmbeddingStub();
        var chat = new ChatStub();
        await using var factory = Factory(embeddings, chat);
        using var client = factory.CreateApiClient();
        HttpContent content = scenario switch
        {
            "missing" => Json(new JsonObject()),
            "empty" => Json(new JsonObject { ["question"] = string.Empty }),
            "blank" => Json(new JsonObject { ["question"] = " \t\n " }),
            "control-only" => Json(new JsonObject { ["question"] = "\u0001\u0002\u0007" }),
            "too-long" => Json(new JsonObject { ["question"] = new string('a', 1001) }),
            "huge-body" => Json(new JsonObject { ["question"] = new string('a', 64 * 1024) }),
            _ => new StringContent("nao e json", Encoding.UTF8, "application/json"),
        };

        using var response = await client.PostAsync("/ask", content, Ct);

        Assert.Equal(scenario == "huge-body" ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(embeddings.Calls);
        Assert.Empty(chat.Requests);
    }

    [Fact]
    public async Task Unrelated_question_is_not_answered_and_chat_is_not_called()
    {
        var embeddings = new EmbeddingStub();
        var chat = new ChatStub();
        await using var factory = Factory(embeddings, chat);
        using var client = factory.CreateApiClient();
        await UploadAsync(client, "a.pdf", "O temavulcao entrou em erupcao.");
        var callsBefore = embeddings.Calls.Count;

        var response = await AskAsync(client, "Qual e a receita de bolo de cenoura?");

        Assert.False(response.Answered);
        Assert.Equal(AskResult.NotAnsweredMessage, response.Answer);
        Assert.Empty(response.Sources);
        Assert.Equal(1, embeddings.Calls.Count - callsBefore);
        Assert.Empty(chat.Requests);
    }

    public static TheoryData<string> UnusableModelOutputs => new()
    {
        "invented-citation", "no-citation", "model-says-no", "invalid-json", "content-filter", "length", "refusal", "azure-content-filter-400",
    };

    [Theory]
    [MemberData(nameof(UnusableModelOutputs))]
    public async Task Unusable_model_output_is_not_answered_and_never_exposed(string scenario)
    {
        const string Sentinel = "SENTINELA-SAIDA-MODELO-7A1C";
        var chat = new ChatStub
        {
            Script = (_, _, _) => Task.FromResult<HttpResponseMessage?>(scenario switch
            {
                "invented-citation" => ChatStub.Completion(ChatStub.Answer(true, Sentinel, "S9", "00000000-0000-0000-0000-000000000000")),
                "no-citation" => ChatStub.Completion(ChatStub.Answer(true, Sentinel)),
                "model-says-no" => ChatStub.Completion(ChatStub.Answer(false, Sentinel, "S1")),
                "invalid-json" => ChatStub.Completion($"{{\"answered\": true, \"answer\": \"{Sentinel}\""),
                "content-filter" => ChatStub.Completion(ChatStub.Answer(true, Sentinel, "S1"), "content_filter"),
                "length" => ChatStub.Completion(ChatStub.Answer(true, Sentinel, "S1"), "length"),
                // Conteúdo válido junto da recusa: só o ramo de ErrorContent em IsUsable o barra.
                "refusal" => ChatStub.Completion(ChatStub.Answer(true, Sentinel, "S1"), refusal: "recuso"),
                _ => EmbeddingStub.Json(
                    HttpStatusCode.BadRequest,
                    $$$"""{"error":{"code":"content_filter","message":"{{{Sentinel}}}","type":null,"param":"prompt"}}"""),
            }),
        };
        await using var factory = Factory(chat: chat);
        using var client = factory.CreateApiClient();
        await UploadAsync(client, "b.pdf", "O temasatelite orbita a Terra.");

        using var response = await client.PostAsync("/ask", Json(new JsonObject { ["question"] = "O que faz o temasatelite?" }), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var parsed = JsonSerializer.Deserialize<AskResponse>(body, JsonSerializerOptions.Web)!;
        Assert.False(parsed.Answered);
        Assert.Equal(AskResult.NotAnsweredMessage, parsed.Answer);
        Assert.Empty(parsed.Sources);
        Assert.DoesNotContain(Sentinel, body, StringComparison.Ordinal);
        Assert.Single(chat.Requests);
    }

    public static TheoryData<string, int> ChatFailures => new()
    {
        { "server-error", 503 },
        { "other-400", 503 },
        { "hang", 504 },
        { "embedding-error", 503 },
    };

    [Theory]
    [MemberData(nameof(ChatFailures))]
    public async Task Chat_failures_map_to_503_or_504(string scenario, int expectedStatus)
    {
        // Factory nova por caso: o circuit breaker do chat é por factory e não contamina o próximo caso.
        var chat = new ChatStub
        {
            Script = scenario switch
            {
                "server-error" => (_, _, _) => Task.FromResult<HttpResponseMessage?>(
                    EmbeddingStub.Json(HttpStatusCode.InternalServerError, """{"error":{"message":"falha"}}""")),
                "other-400" => (_, _, _) => Task.FromResult<HttpResponseMessage?>(EmbeddingStub.Json(
                    HttpStatusCode.BadRequest, """{"error":{"code":"context_length_exceeded","message":"longo demais"}}""")),
                "hang" => Hang,
                _ => null,
            },
        };
        var embeddings = scenario == "embedding-error"
            // A 1ª chamada é a ingestão do upload; a partir da 2ª (embedding da pergunta), o provedor falha.
            ? new EmbeddingStub
            {
                Script = (call, _) => Task.FromResult<HttpResponseMessage?>(call == 0
                    ? null
                    : EmbeddingStub.Json(HttpStatusCode.InternalServerError, """{"error":{"message":"falha"}}""")),
            }
            : new EmbeddingStub();
        (string, string)[] settings = scenario == "hang"
            ? [("Ai:ChatAttemptTimeoutSeconds", "1"), ("Ai:ChatTotalTimeoutSeconds", "2")]
            : [];
        await using var factory = Factory(embeddings, chat, settings);
        using var client = factory.CreateApiClient();
        await UploadAsync(client, "c.pdf", "O temafarol fica no cabo.");

        using var response = await client.PostAsync("/ask", Json(new JsonObject { ["question"] = "Onde fica o temafarol?" }), Ct);

        Assert.Equal(expectedStatus, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Concurrent_questions_beyond_the_limit_get_429()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chat = new ChatStub
        {
            Script = async (_, _, cancellationToken) =>
            {
                await release.Task.WaitAsync(cancellationToken);
                return null;
            },
        };
        await using var factory = Factory(
            chat: chat,
            settings: [("Rag:Retrieval:MaxConcurrentQuestions", "2"), ("Ai:ChatAttemptTimeoutSeconds", "120"), ("Ai:ChatTotalTimeoutSeconds", "120")]);
        using var client = factory.CreateApiClient();
        await UploadAsync(client, "d.pdf", "O temageleira derrete devagar.");

        try
        {
            var requests = Enumerable.Range(0, 4)
                .Select(_ => client.PostAsync("/ask", Json(new JsonObject { ["question"] = "Como a temageleira derrete?" }), Ct))
                .ToList();

            var rejected = await await Task.WhenAny(requests);
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(Ct));
            Assert.Equal("Muitas perguntas em andamento. Tente novamente em instantes.", problem.RootElement.GetProperty("title").GetString());

            release.SetResult();
            var statuses = (await Task.WhenAll(requests)).Select(r => r.StatusCode).ToList();
            Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Question_document_and_provider_error_never_reach_logs_or_responses()
    {
        const string Sentinel = "SENTINELA-CONSULTA-3F9D";
        var chat = new ChatStub
        {
            Script = (_, _, _) => Task.FromResult<HttpResponseMessage?>(EmbeddingStub.Json(
                HttpStatusCode.InternalServerError, $$$"""{"error":{"message":"{{{Sentinel}}} {{{EmbeddingStub.ApiKey}}}"}}""")),
        };
        var logs = new CapturingLoggerProvider();
        await using var factory = Factory(chat: chat).WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
        using var client = factory.CreateApiClient();
        await UploadAsync(client, "e.pdf", $"O temacometa {Sentinel} passa a cada 76 anos.");

        using var response = await client.PostAsync(
            "/ask", Json(new JsonObject { ["question"] = $"Quando passa o temacometa {Sentinel}?" }), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotEmpty(logs.Lines);
        foreach (var secret in new[] { Sentinel, EmbeddingStub.ApiKey })
        {
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.Ordinal));
        }
    }

    private WebApplicationFactory<Program> Factory(EmbeddingStub? embeddings = null, ChatStub? chat = null, params (string Key, string Value)[] settings) =>
        fixture.Factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                EmbeddingStub.Register(services, embeddings ?? new EmbeddingStub());
                ChatStub.Register(services, chat ?? new ChatStub());
            });
        });

    private static async Task<DocumentResponse> UploadAsync(HttpClient client, string fileName, params string[] pages)
    {
        var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(TestPdfs.Build(pages));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(part, "file", fileName);

        using var response = await client.PostAsync("/documents", form, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DocumentResponse>(Ct))!;
    }

    private static async Task<AskResponse> AskAsync(HttpClient client, string question)
    {
        using var response = await client.PostAsync("/ask", Json(new JsonObject { ["question"] = question }), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AskResponse>(Ct))!;
    }

    private static StringContent Json(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    private static async Task<HttpResponseMessage?> Hang(int call, JsonNode request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return null;
    }
}
