namespace RagApi.Evaluation.Core.Metrics;

/// <summary>Preços em US$ por milhão de tokens (os de <c>Ai:Pricing</c>; o juiz usa os do chat).</summary>
public sealed record Prices(decimal EmbeddingPerMillion, decimal ChatInputPerMillion, decimal ChatOutputPerMillion);

/// <summary>
/// Estimativa pessimista feita antes da primeira chamada paga (I24): tokens ≈ caracteres/3 (português fica perto de 3–3,5), top-k páginas inteiras no
/// prompt, saída no teto de <c>MaxOutputTokens</c> e juiz com prompt e saída fixos e generosos.
/// </summary>
public static class CostEstimator
{
    public const int PromptOverheadTokens = 600;
    public const int JudgeOverheadTokens = 1500;
    public const int JudgeOutputTokens = 800;
    public const int JudgeEvaluators = 3;

    public static long Tokens(string text) => (text.Length + 2) / 3;

    public static decimal Estimate(EvalDataset dataset, int topK, int maxOutputTokens, bool judge, Prices prices)
    {
        // Preço zerado faria o teto nunca disparar: falha fechado.
        if (prices.EmbeddingPerMillion <= 0 || prices.ChatInputPerMillion <= 0 || prices.ChatOutputPerMillion <= 0)
        {
            throw new InvalidOperationException("Ai:Pricing precisa de preços maiores que zero para o teto de custo valer.");
        }

        var pages = dataset.Documents.SelectMany(d => d.Pages).ToList();
        var pageTokens = pages.Sum(Tokens);
        var contextTokens = topK * (pages.Count == 0 ? 0 : pages.Max(Tokens));
        var questionTokens = dataset.Questions.Sum(q => Tokens(q.Question));
        var count = dataset.Questions.Count;

        // Ingestão + 2 embeddings por pergunta (passe de retrieval e /ask).
        var embedding = pageTokens + (2 * questionTokens);
        var chatInput = questionTokens + (count * (contextTokens + PromptOverheadTokens));
        var chatOutput = (long)count * maxOutputTokens;

        long judgeInput = 0, judgeOutput = 0;
        if (judge)
        {
            var perQuestion = JudgeOverheadTokens + contextTokens + maxOutputTokens;
            judgeInput = JudgeEvaluators * (questionTokens + (count * perQuestion)
                + dataset.Questions.Sum(q => Tokens(q.ReferenceAnswer ?? string.Empty)));
            judgeOutput = (long)JudgeEvaluators * count * JudgeOutputTokens;
        }

        return PerMillion(embedding, prices.EmbeddingPerMillion)
            + PerMillion(chatInput + judgeInput, prices.ChatInputPerMillion)
            + PerMillion(chatOutput + judgeOutput, prices.ChatOutputPerMillion);
    }

    private static decimal PerMillion(long tokens, decimal price) => tokens * price / 1_000_000m;
}
