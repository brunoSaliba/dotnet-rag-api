using System.Text.Json;
using Microsoft.Extensions.AI;
using RagApi.Application.Abstractions;
using RagApi.Application.Ingestion;

namespace RagApi.Application.Query;

public sealed record AskSettings(int TopK, double MinSimilarity, int MaxOutputTokens, float? Temperature);

/// <summary>O resultado e só números para log (I7): nada da pergunta, dos trechos ou da resposta.</summary>
public sealed record AskOutcome(AskResult Result, int Retrieved, int Relevant, double MaxScore, bool ChatCalled);

/// <summary>Pergunta sanitizada e os top-k em ordem de score; vazio se a pergunta ficou vazia após o sanitize.</summary>
public sealed record Retrieval(string SanitizedQuestion, IReadOnlyList<ChunkSearchResult> Chunks)
{
    public double MaxScore => Chunks.Count == 0 ? 0 : Chunks.Max(chunk => chunk.Score);
}

/// <summary>
/// Pergunta → embedding → top-k → filtro de similaridade → prompt → chat com saída estruturada → validação.
/// Falhas do provedor sobem como <see cref="Ai.AiProviderException"/> (503/504).
/// </summary>
public sealed class AskService(
    IEmbeddingGenerator<string, Embedding<float>> embeddings,
    IDocumentRepository repository,
    IChatClient chat,
    AskSettings settings)
{
    public async Task<AskOutcome> AskAsync(string question, CancellationToken cancellationToken)
    {
        var retrieval = await RetrieveAsync(question, cancellationToken);
        if (retrieval.SanitizedQuestion.Length == 0)
        {
            return new AskOutcome(AskResult.NotAnswered, 0, 0, 0, ChatCalled: false);
        }

        var sanitized = retrieval.SanitizedQuestion;
        var retrieved = retrieval.Chunks;
        var relevant = retrieved.Where(chunk => chunk.Score >= settings.MinSimilarity).ToList();
        var maxScore = retrieval.MaxScore;

        if (relevant.Count == 0)
        {
            // I5: sem contexto suficiente, o chat não é chamado (custo zero e nada para o modelo inventar).
            return new AskOutcome(AskResult.NotAnswered, retrieved.Count, 0, maxScore, ChatCalled: false);
        }

        var prompt = PromptBuilder.Build(sanitized, relevant, PromptBuilder.CreateNonce());
        var response = await chat.GetResponseAsync(prompt.Messages, CreateOptions(prompt.Chunks), cancellationToken);

        var result = IsUsable(response)
            ? AnswerValidator.Validate(response.Text, prompt.Chunks)
            : AskResult.NotAnswered;

        return new AskOutcome(result, retrieved.Count, relevant.Count, maxScore, ChatCalled: true);
    }

    /// <summary>
    /// Sanitização + embedding + top-k, sem filtro de similaridade nem chat. É o mesmo caminho do <see cref="AskAsync"/>;
    /// público para a avaliação offline (FEAT-010) medir o retrieval sem uma cópia que possa divergir.
    /// </summary>
    public async Task<Retrieval> RetrieveAsync(string question, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        var sanitized = TextSanitizer.SanitizeText(question).Trim();
        if (sanitized.Length == 0)
        {
            return new Retrieval(sanitized, []);
        }

        var vector = await embeddings.GenerateVectorAsync(sanitized, cancellationToken: cancellationToken);
        var retrieved = await repository.SearchAsync(vector, settings.TopK, cancellationToken);
        return new Retrieval(sanitized, retrieved);
    }

    /// <summary>Recusa (chega como <see cref="ErrorContent"/>), filtro de conteúdo e resposta cortada não servem.</summary>
    private static bool IsUsable(ChatResponse response) =>
        response.FinishReason != ChatFinishReason.ContentFilter
        && response.FinishReason != ChatFinishReason.Length
        && !response.Messages.SelectMany(message => message.Contents).OfType<ErrorContent>().Any();

    private ChatOptions CreateOptions(IReadOnlyList<LabeledChunk> chunks) => new()
    {
        // D15: JSON Schema strict. O MEAI só liga o strict por esta chave; citations só aceita os rótulos enviados.
        ResponseFormat = ChatResponseFormat.ForJsonSchema(
            CreateSchema(chunks.Select(c => c.Label)),
            schemaName: "resposta_rag",
            schemaDescription: "Resposta baseada apenas nos trechos fornecidos."),
        AdditionalProperties = new AdditionalPropertiesDictionary { ["strict"] = true },
        MaxOutputTokens = settings.MaxOutputTokens,
        Temperature = settings.Temperature,
        // I3: sem tools nem function calling.
        Tools = null,
    };

    public static JsonElement CreateSchema(IEnumerable<string> labels) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object>
            {
                ["answered"] = new Dictionary<string, object> { ["type"] = "boolean" },
                ["answer"] = new Dictionary<string, object> { ["type"] = "string" },
                ["citations"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = labels.ToArray() },
                },
            },
            ["required"] = new[] { "answered", "answer", "citations" },
            ["additionalProperties"] = false,
        });
}
