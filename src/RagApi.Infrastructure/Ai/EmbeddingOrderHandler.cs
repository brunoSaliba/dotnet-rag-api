using System.Net.Http.Headers;
using System.Text.Json;

namespace RagApi.Infrastructure.Ai;

/// <summary>
/// A resposta do provedor é dado não confiável, e o SDK casa vetor e texto pela posição em <c>data[]</c>, sem olhar
/// <c>data[].index</c>. Se o provedor devolver fora de ordem, cada chunk seria gravado com o vetor de outro, sem
/// erro nenhum. Aqui a resposta só passa se <c>data[i].index == i</c>.
/// </summary>
internal sealed class EmbeddingOrderHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return response;
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        using (var json = ParseOrNull(body))
        {
            // JSON inválido segue adiante: o SDK falha ao desserializar e isso já vira 503.
            if (json is not null && !IsInOrder(json.RootElement))
            {
                response.Dispose();
                throw new InvalidDataException("Resposta de embeddings fora de ordem.");
            }
        }

        var content = new ByteArrayContent(body);
        foreach (var header in response.Content.Headers)
        {
            content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        response.Content = content;
        return response;
    }

    private static JsonDocument? ParseOrNull(byte[] body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsInOrder(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        var position = 0;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("index", out var index)
                || !index.TryGetInt32(out var value)
                || value != position)
            {
                return false;
            }

            position++;
        }

        return true;
    }
}
