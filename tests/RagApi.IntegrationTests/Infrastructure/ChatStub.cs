using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RagApi.Infrastructure.Ai;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>
/// Faz o papel de <c>/chat/completions</c> atrás do cliente real (SDK OpenAI + resiliência + mapeamento de erros).
/// Por padrão responde o JSON do contrato citando o primeiro rótulo do <c>enum</c> que a API enviou.
/// </summary>
public sealed class ChatStub : HttpMessageHandler
{
    private int _calls;

    /// <summary>Resposta roteirizada por chamada; null = resposta padrão válida.</summary>
    public Func<int, JsonNode, CancellationToken, Task<HttpResponseMessage?>>? Script { get; init; }

    public ConcurrentQueue<JsonNode> Requests { get; } = new();

    public static void Register(IServiceCollection services, ChatStub stub) =>
        services.AddHttpClient(AiServiceCollectionExtensions.ChatHttpClientName).ConfigurePrimaryHttpMessageHandler(() => stub);

    public static string[] LabelsOf(JsonNode request) =>
        request["response_format"]!["json_schema"]!["schema"]!["properties"]!["citations"]!["items"]!["enum"]!
            .AsArray().Select(label => label!.GetValue<string>()).ToArray();

    /// <summary>Resposta de chat completion com o conteúdo e o finish_reason dados (refusal opcional).</summary>
    public static HttpResponseMessage Completion(string? content, string finishReason = "stop", string? refusal = null)
    {
        var response = new JsonObject
        {
            ["id"] = "chatcmpl-teste",
            ["object"] = "chat.completion",
            ["created"] = 0,
            ["model"] = "gpt-4o-mini",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content, ["refusal"] = refusal },
                ["finish_reason"] = finishReason,
            }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 10, ["completion_tokens"] = 5, ["total_tokens"] = 15 },
        };

        return EmbeddingStub.Json(HttpStatusCode.OK, response.ToJsonString());
    }

    public static string Answer(bool answered, string answer, params string[] citations) =>
        new JsonObject
        {
            ["answered"] = answered,
            ["answer"] = answer,
            ["citations"] = new JsonArray(citations.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
        }.ToJsonString();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
        Requests.Enqueue(body);

        var call = Interlocked.Increment(ref _calls) - 1;
        if (Script is not null && await Script(call, body, cancellationToken) is { } scripted)
        {
            return scripted;
        }

        return Completion(Answer(true, "Resposta de teste baseada no trecho.", LabelsOf(body)[0]));
    }
}
