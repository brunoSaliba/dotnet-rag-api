using RagApi.Evaluation.Core.Metrics;

namespace RagApi.Evaluation.Core.Report;

/// <summary>
/// Parâmetros do run. Só chaves da allowlist entram (I22): a chave do provedor e o endpoint nunca chegam ao relatório.
/// </summary>
public sealed record RunInfo(
    DateTimeOffset StartedAt,
    string Provider,
    string EmbeddingModel,
    string ChatModel,
    string? JudgeModel,
    int TopK,
    double MinSimilarity)
{
    public static RunInfo From(Func<string, string?> setting, DateTimeOffset startedAt, int topK, double minSimilarity, bool judge) =>
        new(
            startedAt,
            setting("Ai:Provider") ?? "OpenAI",
            setting("Ai:EmbeddingModel") ?? "?",
            setting("Ai:ChatModel") ?? "?",
            judge ? setting("Eval:JudgeModel") ?? "gpt-4o-mini" : null,
            topK,
            minSimilarity);
}

/// <summary>Resultado por pergunta, sem o texto da resposta: o relatório resume, os detalhes ficam no log local.</summary>
public sealed record QuestionResult(
    string Id,
    bool Answerable,
    double MaxScore,
    int? HitRank,
    bool Answered,
    IReadOnlyList<ExpectedSource> Cited,
    IReadOnlyDictionary<string, double>? JudgeScores);

/// <param name="ActualCostUsd">Somado dos eventos de uso da API (embeddings e chat); não inclui o juiz.</param>
public sealed record UsageSummary(long InputTokens, long OutputTokens, decimal ActualCostUsd, decimal EstimatedCostUsd);

public sealed record EvalReport(
    RunInfo Run,
    RetrievalSummary Retrieval,
    AnswerSummary Answers,
    IReadOnlyList<SweepRow> Sweep,
    double? RecommendedMinSimilarity,
    IReadOnlyDictionary<string, double> JudgeAverages,
    int JudgeFailures,
    UsageSummary Usage,
    IReadOnlyList<QuestionResult> Questions);
