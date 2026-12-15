using Microsoft.Extensions.Logging;
using RagApi.Application.Ai;

namespace RagApi.Infrastructure.Ai;

public enum AiCallOutcome
{
    Ok,
    ContentFilter,
    Unavailable,
    Timeout,
    Canceled,
}

/// <summary>
/// Um evento por chamada ao provedor (AC9). Só números, enums e o modelo da configuração (I7): nada de pergunta,
/// trecho, resposta ou corpo de erro, em nenhum nível de log.
/// </summary>
internal static partial class AiUsageLog
{
    public const string Category = "RagApi.Ai.Usage";

    public static AiCallOutcome OutcomeOf(Exception exception) => exception switch
    {
        AiProviderException { Kind: AiFailure.Timeout } => AiCallOutcome.Timeout,
        AiProviderException => AiCallOutcome.Unavailable,
        OperationCanceledException => AiCallOutcome.Canceled,
        _ => AiCallOutcome.Unavailable,
    };

    /// <summary>Valor do campo <c>Outcome</c> no log, como no contrato (AC-O1): snake_case, estável para consultas.</summary>
    public static string Name(AiCallOutcome outcome) => outcome switch
    {
        AiCallOutcome.Ok => "ok",
        AiCallOutcome.ContentFilter => "content_filter",
        AiCallOutcome.Timeout => "timeout",
        AiCallOutcome.Canceled => "canceled",
        _ => "unavailable",
    };

    public static void Call(
        ILogger logger,
        string operation,
        string model,
        AiCallOutcome outcome,
        long elapsedMs,
        long? inputTokens,
        long? outputTokens,
        decimal? estimatedCostUsd) =>
        Write(logger, operation, model, Name(outcome), elapsedMs, inputTokens, outputTokens, estimatedCostUsd);

    public static long ElapsedMs(long startTimestamp) => (long)System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

    [LoggerMessage(
        EventId = 9001,
        Level = LogLevel.Information,
        Message = "Chamada de IA: {Operation} ({Model}), {Outcome}, {ElapsedMs} ms, tokens {InputTokens}/{OutputTokens}, custo estimado US$ {EstimatedCostUsd}.")]
    private static partial void Write(
        ILogger logger,
        string operation,
        string model,
        string outcome,
        long elapsedMs,
        long? inputTokens,
        long? outputTokens,
        decimal? estimatedCostUsd);
}
