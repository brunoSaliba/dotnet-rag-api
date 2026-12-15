using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RagApi.Evaluation.Core.Report;

public static class ReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static string ToJson(EvalReport report) => JsonSerializer.Serialize(report, JsonOptions);

    public static string ToMarkdown(EvalReport report)
    {
        var run = report.Run;
        var md = new StringBuilder();
        md.AppendLine("# Avaliação do RAG").AppendLine();
        md.AppendLine(Pt, $"- Execução: {run.StartedAt:yyyy-MM-dd HH:mm} UTC");
        md.AppendLine(Pt, $"- Provedor: {run.Provider}; embedding `{run.EmbeddingModel}`; chat `{run.ChatModel}`; juiz {(run.JudgeModel is null ? "desligado" : $"`{run.JudgeModel}`")}");
        md.AppendLine(Pt, $"- TopK {run.TopK}; MinSimilarity {run.MinSimilarity.ToString("0.00", Pt)}; {report.Questions.Count} perguntas ({report.Questions.Count(q => !q.Answerable)} sem resposta)");
        md.AppendLine();

        md.AppendLine("## Resumo").AppendLine();
        md.AppendLine("| Métrica | Valor |").AppendLine("|---|---|");
        md.AppendLine(Pt, $"| Hit@{run.TopK} (retrieval) | {Pct(report.Retrieval.HitRate)} |");
        md.AppendLine(Pt, $"| MRR (retrieval) | {report.Retrieval.Mrr.ToString("0.00", Pt)} |");
        md.AppendLine(Pt, $"| Perguntas com resposta respondidas | {Pct(report.Answers.AnswerRate)} |");
        md.AppendLine(Pt, $"| Perguntas sem resposta recusadas (\"não sei\") | {Pct(report.Answers.CorrectRefusalRate)} |");
        md.AppendLine(Pt, $"| Precisão das citações ({report.Answers.Citations} citações) | {Pct(report.Answers.CitationPrecision)} |");
        foreach (var (metric, value) in report.JudgeAverages.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            md.AppendLine(Pt, $"| Juiz: {metric} (1–5) | {value.ToString("0.00", Pt)} |");
        }

        if (report.Run.JudgeModel is not null)
        {
            md.AppendLine(Pt, $"| Juiz: avaliações com falha (fora das médias) | {report.JudgeFailures} |");
        }

        md.AppendLine(Pt, $"| Tokens da API (entrada/saída) | {report.Usage.InputTokens}/{report.Usage.OutputTokens} |");
        md.AppendLine(Pt, $"| Custo da API (real, sem juiz) | US$ {report.Usage.ActualCostUsd.ToString("0.0000", Pt)} |");
        md.AppendLine(Pt, $"| Custo estimado antes do run (teto) | US$ {report.Usage.EstimatedCostUsd.ToString("0.0000", Pt)} |");
        md.AppendLine();

        md.AppendLine("## Varredura do limiar (MinSimilarity)").AppendLine();
        md.AppendLine("Sobre o maior score do retrieval de cada pergunta, sem o LLM.").AppendLine();
        md.AppendLine("| Limiar | Sem resposta barradas antes do LLM | Com resposta perdidas |").AppendLine("|---|---|---|");
        foreach (var row in report.Sweep)
        {
            md.AppendLine(Pt, $"| {row.Threshold.ToString("0.00", Pt)} | {Pct(row.UnanswerableBlocked)} | {Pct(row.AnswerableLost)} |");
        }

        md.AppendLine();
        md.AppendLine(report.RecommendedMinSimilarity is { } recommended
            ? string.Create(Pt, $"**Teto recomendado:** {recommended:0.00}, o maior limiar que não perde nenhuma pergunta com resposta deste dataset. Não tem margem: escolha um valor um pouco abaixo.")
            : "**Recomendado:** nenhum limiar da faixa preserva todas as perguntas com resposta; revise o retrieval.");
        md.AppendLine();

        md.AppendLine("## Por pergunta").AppendLine();
        md.AppendLine("| Id | Com resposta | Maior score | Posição do acerto | Respondeu | Citações |").AppendLine("|---|---|---|---|---|---|");
        foreach (var q in report.Questions)
        {
            var cited = q.Cited.Count == 0 ? "—" : string.Join(", ", q.Cited.Select(c => $"{c.FileName}#{c.Page}"));
            md.AppendLine(Pt, $"| {q.Id} | {(q.Answerable ? "sim" : "não")} | {q.MaxScore.ToString("0.00", Pt)} | {(q.HitRank?.ToString(Pt) ?? "—")} | {(q.Answered ? "sim" : "não")} | {cited} |");
        }

        return md.ToString();
    }

    private static string Pct(double value) => value.ToString("0%", Pt);
}
