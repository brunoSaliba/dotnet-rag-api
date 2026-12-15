using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Polly;
using Polly.Timeout;
using RagApi.Application.Ai;

namespace RagApi.Infrastructure.Ai;

/// <summary>
/// Traduz as falhas do SDK e da resiliência em <see cref="AiProviderException"/> (503/504), sem carregar a exceção
/// original: a mensagem dela pode conter o corpo de erro do provedor (I7). O log registra só o tipo.
/// </summary>
public sealed partial class ProviderErrorMappingEmbeddingGenerator(
    IEmbeddingGenerator<string, Embedding<float>> inner,
    ILogger<ProviderErrorMappingEmbeddingGenerator> logger)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GenerateAsync(values, options, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Prazo do upload (o middleware responde 504) ou cliente que abortou: não é falha do provedor.
            throw;
        }
        catch (Exception ex) when (ProviderFailures.IsProviderFailure(ex))
        {
            var kind = ProviderFailures.KindOf(ex);
            LogProviderFailure(logger, kind, ex.GetType().Name, ProviderFailures.StatusOf(ex));
            throw new AiProviderException(kind);
        }
    }


    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha no provedor de IA: {Kind} ({ExceptionType}, HTTP {Status}).")]
    private static partial void LogProviderFailure(ILogger logger, AiFailure kind, string exceptionType, int status);
}
