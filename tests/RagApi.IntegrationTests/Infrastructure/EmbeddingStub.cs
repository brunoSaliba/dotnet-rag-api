using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RagApi.Application.Domain;
using RagApi.Infrastructure.Ai;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>
/// Faz o papel da API de embeddings atrás do cliente real (SDK OpenAI + resiliência + mapeamento de erros).
/// Registra cada chamada e devolve vetores determinísticos: o mesmo texto dá sempre o mesmo vetor.
/// </summary>
public sealed partial class EmbeddingStub : HttpMessageHandler
{
    public const string ApiKey = "teste-SENTINELA-CHAVE-9C2E-nao-e-real";

    private int _calls;

    /// <summary>Resposta roteirizada por chamada (índice a partir de 0); null = resposta válida.</summary>
    public Func<int, CancellationToken, Task<HttpResponseMessage?>>? Script { get; init; }

    /// <summary>Dimensão devolvida (a válida é 1536).</summary>
    public int Dimensions { get; init; } = EmbeddingSpec.Dimensions;

    /// <summary>Devolve data[] com os índices invertidos (resposta fora de ordem).</summary>
    public bool ReverseIndices { get; init; }

    public ConcurrentQueue<RecordedCall> Calls { get; } = new();

    public int BatchCalls => Calls.Count(call => call.Inputs > 0);

    public static void Register(IServiceCollection services, EmbeddingStub stub) =>
        services.AddHttpClient(AiServiceCollectionExtensions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        var inputs = body["input"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        Calls.Enqueue(new RecordedCall(request.RequestUri!, request.Headers.Authorization?.ToString(), inputs.Count));

        var call = Interlocked.Increment(ref _calls) - 1;
        if (Script is not null && await Script(call, cancellationToken) is { } scripted)
        {
            return scripted;
        }

        var base64 = body["encoding_format"]?.GetValue<string>() == "base64";
        var data = new JsonArray();
        for (var i = 0; i < inputs.Count; i++)
        {
            var vector = VectorFor(inputs[i], Dimensions);
            JsonNode embedding = base64
                ? JsonValue.Create(Convert.ToBase64String(vector.SelectMany(BitConverter.GetBytes).ToArray()))
                : new JsonArray(vector.Select(value => (JsonNode)JsonValue.Create(value)).ToArray());
            var index = ReverseIndices ? inputs.Count - 1 - i : i;
            data.Add(new JsonObject { ["object"] = "embedding", ["index"] = index, ["embedding"] = embedding });
        }

        var response = new JsonObject
        {
            ["object"] = "list",
            ["data"] = data,
            ["model"] = body["model"]!.GetValue<string>(),
            ["usage"] = new JsonObject { ["prompt_tokens"] = inputs.Count, ["total_tokens"] = inputs.Count },
        };

        return Json(HttpStatusCode.OK, response.ToJsonString());
    }

    public static Task<HttpResponseMessage?> Raw(HttpStatusCode status, string body) =>
        Task.FromResult<HttpResponseMessage?>(Json(status, body));

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>
    /// Controle de similaridade para os testes do /ask: 16 eixos espalhados por hash do texto (textos diferentes
    /// ficam quase ortogonais, score ≈ 0) e peso forte num eixo reservado por palavra-tema (<c>tema...</c>):
    /// pergunta e trecho com a mesma palavra-tema têm score ≈ 0,96.
    /// </summary>
    public static float[] VectorFor(string text, int dimensions)
    {
        var vector = new float[dimensions];
        var topicAxes = dimensions > 2 * TopicAxes ? TopicAxes : 0;
        var hash = (uint)StableHash(text) | 1u; // xorshift não sai do zero.
        for (var i = 0; i < 16; i++)
        {
            vector[hash % (uint)(dimensions - topicAxes)] += 1f;
            // xorshift32: os bits baixos dependem de todos os bits. Um LCG módulo potência de 2 (dimensões − eixos
            // de tema = 1024) faria todos os textos percorrerem a mesma órbita, e textos sem relação colidiriam.
            hash ^= hash << 13;
            hash ^= hash >> 17;
            hash ^= hash << 5;
        }

        if (topicAxes > 0)
        {
            foreach (Match topic in TopicPattern().Matches(text))
            {
                vector[dimensions - topicAxes + ((uint)StableHash(topic.Value.ToLowerInvariant()) % (uint)topicAxes)] = 20f;
            }
        }

        return vector;
    }

    // 512 eixos de tema: duas palavras-tema distintas colidem com chance de 1/512 por par.
    private const int TopicAxes = 512;

    [GeneratedRegex(@"\btema[a-z0-9]+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TopicPattern();

    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = 17;
            foreach (var c in text)
            {
                hash = (hash * 31) + c;
            }

            return hash;
        }
    }

    public sealed record RecordedCall(Uri Uri, string? Authorization, int Inputs);
}
