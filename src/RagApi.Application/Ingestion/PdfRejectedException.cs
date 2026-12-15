namespace RagApi.Application.Ingestion;

public enum PdfRejectionReason
{
    Malformed,
    Encrypted,
    TooManyPages,
    TooMuchText,
    DecompressionLimit,
    UnsupportedEncoding,
    NoExtractableText,

    /// <summary>O processo de parse estourou tempo, memória ou saída, ou devolveu algo inválido.</summary>
    ProcessingLimit,

    /// <summary>O texto gera mais chunks que <c>MaxChunksPerDocument</c>: recusado antes de qualquer embedding.</summary>
    TooManyChunks,
}

/// <summary>
/// PDF recusado. A mensagem é fixa por motivo e não há inner exception: o texto das exceções do parser
/// pode carregar trechos do arquivo e não deve chegar a respostas nem a logs (invariante I7).
/// </summary>
public sealed class PdfRejectedException(PdfRejectionReason reason)
    : Exception($"PDF rejeitado: {reason}.")
{
    public PdfRejectionReason Reason { get; } = reason;
}
