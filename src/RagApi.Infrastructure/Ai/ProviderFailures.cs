using System.ClientModel;
using System.Text.Json;
using Polly;
using Polly.Timeout;
using RagApi.Application.Ai;

namespace RagApi.Infrastructure.Ai;

/// <summary>Classificação comum das falhas do SDK e da resiliência (embedding e chat).</summary>
internal static class ProviderFailures
{
    /// <summary>Só falhas do provedor/transporte; bug de código continua sendo 500 (não vira um 503 enganoso).</summary>
    public static bool IsProviderFailure(Exception ex) =>
        ex is ClientResultException or HttpRequestException or ExecutionRejectedException or JsonException
            or InvalidDataException or InvalidOperationException or OperationCanceledException;

    public static AiFailure KindOf(Exception ex) =>
        ex is TimeoutRejectedException or OperationCanceledException ? AiFailure.Timeout : AiFailure.Unavailable;

    public static int StatusOf(Exception ex) => (ex as ClientResultException)?.Status ?? 0;

    /// <summary>
    /// Azure OpenAI recusa o prompt com HTTP 400 e <c>error.code == "content_filter"</c>. O corpo é lido só para
    /// classificar e nunca é logado (a <c>Message</c> da exceção já o contém, por isso ela também não é logada).
    /// </summary>
    public static bool IsContentFilter(Exception ex)
    {
        if (ex is not ClientResultException { Status: 400 } clientError
            || clientError.GetRawResponse()?.Content is not { } content)
        {
            return false;
        }

        try
        {
            using var json = JsonDocument.Parse(content.ToMemory());
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String
                && code.ValueEquals("content_filter");
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
