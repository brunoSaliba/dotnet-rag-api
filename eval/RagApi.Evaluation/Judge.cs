using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using OpenAI;
using RagApi.Evaluation.Core;

namespace RagApi.Evaluation;

/// <summary>LLM-as-judge (D28 a): notas de 1 a 5 para fundamentação, relevância e equivalência com a referência.</summary>
internal static class Judge
{
    private static readonly string[] Metrics =
    [
        GroundednessEvaluator.GroundednessMetricName,
        RelevanceEvaluator.RelevanceMetricName,
        EquivalenceEvaluator.EquivalenceMetricName,
    ];

    /// <summary>Mesmo provedor da API; no Azure, o endpoint v1 (D13), que aceita a chave como Bearer.</summary>
    public static IChatClient Create(string provider, string? endpoint, string apiKey, string model)
    {
        var options = new OpenAIClientOptions { NetworkTimeout = TimeSpan.FromSeconds(60) };
        if (string.Equals(provider, "AzureOpenAI", StringComparison.OrdinalIgnoreCase))
        {
            options.Endpoint = new Uri($"{endpoint?.TrimEnd('/')}/openai/v1/");
        }

        return new OpenAIClient(new ApiKeyCredential(apiKey), options).GetChatClient(model).AsIChatClient();
    }

    public const int MetricCount = 3;

    /// <param name="groundingContext">
    /// Os trechos que foram ao chat (score acima do limiar), em texto puro: o /ask envia os mesmos trechos, mas
    /// neutralizados e rotulados pelo PromptBuilder.
    /// </param>
    /// <returns>As notas obtidas; uma métrica com erro do avaliador fica de fora (o chamador conta como falha).</returns>
    public static async Task<Dictionary<string, double>> EvaluateAsync(
        IChatClient judge, EvalQuestion question, string answer, string groundingContext, CancellationToken cancellationToken)
    {
        var evaluator = new CompositeEvaluator(new GroundednessEvaluator(), new RelevanceEvaluator(), new EquivalenceEvaluator());
        var result = await evaluator.EvaluateAsync(
            [new ChatMessage(ChatRole.User, question.Question)],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)),
            new ChatConfiguration(judge),
            [new GroundednessEvaluatorContext(groundingContext), new EquivalenceEvaluatorContext(question.ReferenceAnswer ?? string.Empty)],
            cancellationToken);

        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var name in Metrics)
        {
            if (result.TryGet<NumericMetric>(name, out var metric) && metric?.Value is { } value)
            {
                scores[name] = value;
            }
        }

        return scores;
    }
}
