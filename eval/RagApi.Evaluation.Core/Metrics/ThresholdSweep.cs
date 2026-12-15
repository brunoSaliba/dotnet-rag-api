namespace RagApi.Evaluation.Core.Metrics;

/// <param name="UnanswerableBlocked">Fração das perguntas sem resposta barradas antes do LLM (maior é melhor).</param>
/// <param name="AnswerableLost">Fração das perguntas com resposta barradas por engano (menor é melhor).</param>
public sealed record SweepRow(double Threshold, double UnanswerableBlocked, double AnswerableLost);

/// <summary>
/// Simula o filtro <c>MinSimilarity</c> sobre o maior score do retrieval de cada pergunta. Ignora de propósito o
/// <c>answered</c> do LLM: a varredura mede só o limiar, não a recusa do modelo.
/// </summary>
public static class ThresholdSweep
{
    public static IReadOnlyList<double> DefaultThresholds { get; } =
        Enumerable.Range(2, 11).Select(i => Math.Round(i * 0.05, 2)).ToArray();

    public static IReadOnlyList<SweepRow> Compute(IEnumerable<(bool Answerable, double MaxScore)> items, IEnumerable<double> thresholds)
    {
        var list = items.ToList();
        var answerable = list.Where(i => i.Answerable).ToList();
        var unanswerable = list.Where(i => !i.Answerable).ToList();

        return thresholds
            .Select(t => new SweepRow(
                t,
                Fraction(unanswerable.Count(i => i.MaxScore < t), unanswerable.Count),
                Fraction(answerable.Count(i => i.MaxScore < t), answerable.Count)))
            .ToList();
    }

    /// <summary>
    /// Maior limiar que não perde nenhuma pergunta com resposta; null se nenhum serve ou se não há pergunta com resposta.
    /// Fica colado no menor score bom do dataset, sem margem: use como teto, não como valor final.
    /// </summary>
    public static double? Recommend(IReadOnlyList<SweepRow> rows, int answerableQuestions) =>
        answerableQuestions == 0 ? null : rows.Where(r => r.AnswerableLost == 0).Select(r => (double?)r.Threshold).Max();

    private static double Fraction(int count, int total) => total == 0 ? 0 : count / (double)total;
}
