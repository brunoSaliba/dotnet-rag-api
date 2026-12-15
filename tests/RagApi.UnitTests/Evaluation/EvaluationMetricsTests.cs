using RagApi.Evaluation.Core;
using RagApi.Evaluation.Core.Metrics;
using RagApi.Evaluation.Core.Report;

namespace RagApi.UnitTests.Evaluation;

public sealed class EvaluationMetricsTests
{
    private static EvalQuestion Answerable(string id, params (string File, int Page)[] expected) =>
        new(id, "pergunta", true, "referência", expected.Select(e => new ExpectedSource(e.File, e.Page)).ToList());

    private static EvalQuestion Unanswerable(string id) => new(id, "pergunta", false, null, []);

    [Fact]
    public void Embedded_dataset_meets_the_acceptance_criteria()
    {
        var dataset = EvalDataset.LoadEmbedded();

        Assert.True(dataset.Questions.Count >= 30);
        Assert.True(dataset.Questions.Count(q => !q.Answerable) >= dataset.Questions.Count * 0.25);
    }

    [Fact]
    public void Hit_rate_and_mrr_use_the_first_expected_page_any_of_and_ignore_unanswerable()
    {
        var first = Answerable("a", ("doc.pdf", 2));
        var multi = Answerable("b", ("doc.pdf", 9), ("doc.pdf", 3));
        var miss = Answerable("c", ("doc.pdf", 7));
        var ranked = new[] { new RetrievedSource("doc.pdf", 2, 0.9), new RetrievedSource("doc.pdf", 3, 0.8) };

        Assert.Equal(1, RetrievalMetrics.FirstHitRank(first, ranked));
        Assert.Equal(2, RetrievalMetrics.FirstHitRank(multi, ranked));
        Assert.Null(RetrievalMetrics.FirstHitRank(miss, ranked));

        var summary = RetrievalMetrics.Compute([(first, 1), (multi, 2), (miss, null), (Unanswerable("u"), null)]);

        Assert.Equal(3, summary.Questions);
        Assert.Equal(2 / 3.0, summary.HitRate, 6);
        Assert.Equal((1 + 0.5 + 0) / 3, summary.Mrr, 6);
    }

    [Fact]
    public void Sweep_uses_max_score_only_and_recommends_the_highest_threshold_that_loses_no_answerable()
    {
        var rows = ThresholdSweep.Compute(
            [(true, 0.62), (true, 0.41), (false, 0.38), (false, 0.20)],
            [0.30, 0.40, 0.45]);

        Assert.Equal([0.5, 1.0, 1.0], rows.Select(r => r.UnanswerableBlocked));
        Assert.Equal([0.0, 0.0, 0.5], rows.Select(r => r.AnswerableLost));
        Assert.Equal(0.40, ThresholdSweep.Recommend(rows, answerableQuestions: 2));
        Assert.Null(ThresholdSweep.Recommend([new SweepRow(0.3, 1, 0.1)], answerableQuestions: 2));
        Assert.Null(ThresholdSweep.Recommend([new SweepRow(0.3, 1, 0)], answerableQuestions: 0));
    }

    [Fact]
    public void Answer_metrics_count_refusals_and_citation_precision_on_answerable_only()
    {
        var a = Answerable("a", ("doc.pdf", 1));
        var b = Answerable("b", ("doc.pdf", 2));
        var summary = AnswerMetrics.Compute(
        [
            new AnswerObservation(a, true, [new ExpectedSource("doc.pdf", 1), new ExpectedSource("doc.pdf", 5)]),
            new AnswerObservation(b, false, []),
            new AnswerObservation(Unanswerable("u1"), false, []),
            new AnswerObservation(Unanswerable("u2"), true, [new ExpectedSource("doc.pdf", 4)]),
        ]);

        Assert.Equal(0.5, summary.AnswerRate);
        Assert.Equal(0.5, summary.CorrectRefusalRate);
        Assert.Equal(2, summary.Citations);
        Assert.Equal(0.5, summary.CitationPrecision);
    }

    [Fact]
    public void Cost_estimate_grows_with_the_judge_and_is_checked_before_any_call()
    {
        var dataset = EvalDataset.LoadEmbedded();
        var prices = new Prices(0.02m, 0.15m, 0.60m);

        var withoutJudge = CostEstimator.Estimate(dataset, topK: 5, maxOutputTokens: 800, judge: false, prices);
        var withJudge = CostEstimator.Estimate(dataset, topK: 5, maxOutputTokens: 800, judge: true, prices);

        Assert.True(withoutJudge > 0);
        Assert.True(withJudge > withoutJudge);
        Assert.True(withJudge < 0.50m, $"O padrão do teto (US$ 0,50) deve cobrir um run completo; estimado {withJudge}.");
        Assert.Throws<InvalidOperationException>(() =>
            CostEstimator.Estimate(dataset, 5, 800, judge: false, prices with { ChatInputPerMillion = 0 }));
    }

    [Fact]
    public void Report_never_contains_the_api_key_or_endpoint()
    {
        const string Sentinel = "SENTINELA-CHAVE-NAO-PODE-VAZAR";
        var settings = new Dictionary<string, string?>
        {
            ["Ai:ApiKey"] = Sentinel,
            ["Ai:Endpoint"] = $"https://{Sentinel}.example",
            ["Ai:Provider"] = "OpenAI",
            ["Ai:EmbeddingModel"] = "text-embedding-3-small",
            ["Ai:ChatModel"] = "gpt-4o-mini",
        };
        var run = RunInfo.From(key => settings.GetValueOrDefault(key), DateTimeOffset.UnixEpoch, 5, 0.3, judge: true);
        var report = new EvalReport(
            run,
            new RetrievalSummary(1, 1, 1),
            new AnswerSummary(1, 1, 1, 1),
            [new SweepRow(0.3, 1, 0)],
            0.3,
            new Dictionary<string, double> { ["Groundedness"] = 5 },
            0,
            new UsageSummary(10, 5, 0.001m, 0.01m),
            [new QuestionResult("a", true, 0.8, 1, true, [new ExpectedSource("doc.pdf", 1)], null)]);

        Assert.DoesNotContain(Sentinel, ReportWriter.ToJson(report), StringComparison.Ordinal);
        Assert.DoesNotContain(Sentinel, ReportWriter.ToMarkdown(report), StringComparison.Ordinal);
    }
}
