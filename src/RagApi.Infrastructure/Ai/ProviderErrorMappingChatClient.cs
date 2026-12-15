using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagApi.Application.Ai;

namespace RagApi.Infrastructure.Ai;

/// <summary>
/// Mesmo mapeamento do embedding (503/504 sem a exceção original, I7). A exceção é o content filter do Azure no
/// prompt: vira uma resposta com <see cref="ChatFinishReason.ContentFilter"/>, que a consulta trata como "não sei".
/// </summary>
public sealed partial class ProviderErrorMappingChatClient(IChatClient inner, ILogger<ProviderErrorMappingChatClient> logger)
    : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Prazo do /ask (o middleware responde 504) ou cliente que abortou: não é falha do provedor.
            throw;
        }
        catch (Exception ex) when (ProviderFailures.IsContentFilter(ex))
        {
            LogContentFiltered(logger);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Empty)) { FinishReason = ChatFinishReason.ContentFilter };
        }
        catch (Exception ex) when (ProviderFailures.IsProviderFailure(ex))
        {
            var kind = ProviderFailures.KindOf(ex);
            LogProviderFailure(logger, kind, ex.GetType().Name, ProviderFailures.StatusOf(ex));
            throw new AiProviderException(kind);
        }
    }

    /// <summary>A consulta não usa streaming; sem este bloqueio, o caminho escaparia do mapeamento de erros.</summary>
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming não é usado pela API.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha no provedor de IA (chat): {Kind} ({ExceptionType}, HTTP {Status}).")]
    private static partial void LogProviderFailure(ILogger logger, AiFailure kind, string exceptionType, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prompt bloqueado pelo filtro de conteúdo do provedor.")]
    private static partial void LogContentFiltered(ILogger logger);
}
