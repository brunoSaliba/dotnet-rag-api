namespace RagApi.Evaluation.Core.Metrics;

/// <summary>Um trecho recuperado, na ordem do top-k.</summary>
public sealed record RetrievedSource(string FileName, int Page, double Score);

/// <param name="HitRate">Hit@k: fração das perguntas com resposta cuja página esperada veio no top-k.</param>
/// <param name="Mrr">Mean Reciprocal Rank: média de 1/posição do primeiro acerto (0 sem acerto).</param>
public sealed record RetrievalSummary(int Questions, double HitRate, double Mrr);

public static class RetrievalMetrics
{
    /// <summary>Posição (1-based) do primeiro trecho de uma página esperada, ou null.</summary>
    public static int? FirstHitRank(EvalQuestion question, IReadOnlyList<RetrievedSource> ranked)
    {
        for (var i = 0; i < ranked.Count; i++)
        {
            if (question.Expected.Any(e => e.FileName == ranked[i].FileName && e.Page == ranked[i].Page))
            {
                return i + 1;
            }
        }

        return null;
    }

    /// <summary>Só perguntas com resposta: nas sem resposta não existe trecho certo.</summary>
    public static RetrievalSummary Compute(IEnumerable<(EvalQuestion Question, int? HitRank)> results)
    {
        var answerable = results.Where(r => r.Question.Answerable).ToList();
        if (answerable.Count == 0)
        {
            return new RetrievalSummary(0, 0, 0);
        }

        var hitRate = answerable.Count(r => r.HitRank is not null) / (double)answerable.Count;
        var mrr = answerable.Sum(r => r.HitRank is { } rank ? 1.0 / rank : 0) / answerable.Count;
        return new RetrievalSummary(answerable.Count, hitRate, mrr);
    }
}
