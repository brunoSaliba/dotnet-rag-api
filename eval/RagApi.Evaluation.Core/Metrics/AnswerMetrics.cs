namespace RagApi.Evaluation.Core.Metrics;

public sealed record AnswerObservation(EvalQuestion Question, bool Answered, IReadOnlyList<ExpectedSource> Cited);

/// <param name="AnswerRate">Perguntas com resposta que foram respondidas.</param>
/// <param name="CorrectRefusalRate">Perguntas sem resposta que receberam "não sei".</param>
/// <param name="CitationPrecision">Das citações em respostas a perguntas com resposta, fração em páginas esperadas.</param>
public sealed record AnswerSummary(double AnswerRate, double CorrectRefusalRate, double CitationPrecision, int Citations);

public static class AnswerMetrics
{
    public static AnswerSummary Compute(IEnumerable<AnswerObservation> observations)
    {
        var list = observations.ToList();
        var answerable = list.Where(o => o.Question.Answerable).ToList();
        var unanswerable = list.Where(o => !o.Question.Answerable).ToList();

        var citations = answerable.Where(o => o.Answered).SelectMany(o => o.Cited.Select(c => (o.Question, Cited: c))).ToList();
        var correct = citations.Count(c => c.Question.Expected.Contains(c.Cited));

        return new AnswerSummary(
            Fraction(answerable.Count(o => o.Answered), answerable.Count),
            Fraction(unanswerable.Count(o => !o.Answered), unanswerable.Count),
            Fraction(correct, citations.Count),
            citations.Count);
    }

    private static double Fraction(int count, int total) => total == 0 ? 0 : count / (double)total;
}
