using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagApi.Application.Ai;

namespace RagApi.Infrastructure.Ai;

/// <summary>
/// Por fora do mapeamento de erros: vê o <see cref="AiProviderException.Kind"/> e o content filter já traduzidos.
/// Não usa o <c>UseLogging</c> do MEAI, que em Trace loga mensagens e respostas inteiras (I7).
/// </summary>
public sealed class UsageLoggingChatClient(IChatClient inner, string model, AiPricingOptions pricing, ILoggerFactory loggerFactory)
    : DelegatingChatClient(inner)
{
    private readonly ILogger _logger = loggerFactory.CreateLogger(AiUsageLog.Category);

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            var input = response.Usage?.InputTokenCount;
            var output = response.Usage?.OutputTokenCount;
            var outcome = response.FinishReason == ChatFinishReason.ContentFilter ? AiCallOutcome.ContentFilter : AiCallOutcome.Ok;
            AiUsageLog.Call(_logger, "chat", model, outcome, AiUsageLog.ElapsedMs(start), input, output, pricing.ChatCost(input, output));
            return response;
        }
        catch (Exception ex)
        {
            AiUsageLog.Call(_logger, "chat", model, AiUsageLog.OutcomeOf(ex), AiUsageLog.ElapsedMs(start), null, null, null);
            throw;
        }
    }

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming não é usado pela API.");
}
