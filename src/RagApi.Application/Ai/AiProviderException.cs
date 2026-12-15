namespace RagApi.Application.Ai;

public enum AiFailure
{
    /// <summary>Erro do provedor, rede, circuito aberto ou resposta fora do contrato → 503.</summary>
    Unavailable,

    /// <summary>Tempo da tentativa, do lote ou do SDK esgotado → 504.</summary>
    Timeout,
}

/// <summary>
/// Falha do provedor de IA já traduzida. Não carrega <see cref="Exception.InnerException"/> nem a mensagem original:
/// a mensagem de <c>ClientResultException</c> inclui o corpo do erro do provedor (I7).
/// </summary>
public sealed class AiProviderException(AiFailure kind) : Exception("O provedor de IA falhou.")
{
    public AiFailure Kind { get; } = kind;
}
