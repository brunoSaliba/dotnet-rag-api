using System.Text.Json;
using RagApi.Application.Ingestion;

namespace RagApi.Application.Query;

public sealed record AskSource(Guid DocumentId, string FileName, int PageNumber, string Excerpt, double Score);

public sealed record AskResult(bool Answered, string Answer, IReadOnlyList<AskSource> Sources)
{
    public const string NotAnsweredMessage = "Não encontrei nos documentos informação suficiente para responder.";

    public static AskResult NotAnswered { get; } = new(false, NotAnsweredMessage, []);
}

/// <summary>
/// A saída do modelo é dado não confiável (I20): só vira resposta se for o JSON do contrato, com answered=true,
/// texto não vazio e ao menos uma citação de um trecho enviado nesta consulta (I4). Qualquer outra coisa é
/// "não sei", sem expor o texto bruto.
/// </summary>
public static class AnswerValidator
{
    public const int MaxAnswerChars = 8000;
    public const int MaxExcerptChars = 300;

    public static AskResult Validate(string? modelOutput, IReadOnlyList<LabeledChunk> chunks)
    {
        if (string.IsNullOrWhiteSpace(modelOutput) || !TryParse(modelOutput, out var answered, out var answer, out var citations))
        {
            return AskResult.NotAnswered;
        }

        if (!answered || string.IsNullOrWhiteSpace(answer))
        {
            return AskResult.NotAnswered;
        }

        var byLabel = chunks.ToDictionary(c => c.Label, StringComparer.Ordinal);
        var cited = citations
            .Distinct(StringComparer.Ordinal)
            .Select(label => byLabel.GetValueOrDefault(label))
            .OfType<LabeledChunk>()
            .OrderByDescending(c => c.Chunk.Score)
            .Select(c => new AskSource(
                c.Chunk.DocumentId,
                c.Chunk.FileName,
                c.Chunk.PageNumber,
                TextSanitizer.Truncate(c.Chunk.Content, MaxExcerptChars),
                c.Chunk.Score))
            .ToList();

        return cited.Count == 0
            ? AskResult.NotAnswered
            : new AskResult(true, TextSanitizer.Truncate(answer.Trim(), MaxAnswerChars), cited);
    }

    private static bool TryParse(string json, out bool answered, out string answer, out List<string> citations)
    {
        answered = false;
        answer = string.Empty;
        citations = [];

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("answered", out var answeredElement)
                || answeredElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !root.TryGetProperty("answer", out var answerElement)
                || answerElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("citations", out var citationsElement)
                || citationsElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            answered = answeredElement.GetBoolean();
            answer = answerElement.GetString()!;
            citations = citationsElement.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .ToList();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
