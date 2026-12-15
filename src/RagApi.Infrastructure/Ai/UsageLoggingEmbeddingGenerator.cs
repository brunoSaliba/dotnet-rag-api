using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagApi.Application.Ai;

namespace RagApi.Infrastructure.Ai;

/// <summary>Por fora do mapeamento de erros: vê o <see cref="AiProviderException.Kind"/> já traduzido.</summary>
public sealed class UsageLoggingEmbeddingGenerator(
    IEmbeddingGenerator<string, Embedding<float>> inner,
    string model,
    AiPricingOptions pricing,
    ILoggerFactory loggerFactory)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    private readonly ILogger _logger = loggerFactory.CreateLogger(AiUsageLog.Category);

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var result = await base.GenerateAsync(values, options, cancellationToken);
            var tokens = result.Usage?.InputTokenCount;
            AiUsageLog.Call(_logger, "embedding", model, AiCallOutcome.Ok, AiUsageLog.ElapsedMs(start), tokens, null,
                AiPricingOptions.Cost(tokens, pricing.EmbeddingPerMillionTokens));
            return result;
        }
        catch (Exception ex)
        {
            AiUsageLog.Call(_logger, "embedding", model, AiUsageLog.OutcomeOf(ex), AiUsageLog.ElapsedMs(start), null, null, null);
            throw;
        }
    }
}
