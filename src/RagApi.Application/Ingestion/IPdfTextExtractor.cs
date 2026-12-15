namespace RagApi.Application.Ingestion;

/// <summary>
/// Porta de extração de texto de PDF. A implementação (Infrastructure) deve rejeitar com
/// <see cref="PdfRejectedException"/> tudo que violar os limites, sem repassar mensagens do parser.
/// Assíncrona e cancelável: a implementação da API faz o parse em outro processo (I13 da FEAT-003).
/// </summary>
public interface IPdfTextExtractor
{
    Task<ExtractedPdf> ExtractAsync(ReadOnlyMemory<byte> pdf, PdfExtractionLimits limits, CancellationToken cancellationToken);
}

public sealed record PdfExtractionLimits(int MaxPages, int MaxExtractedChars);

/// <param name="PageNumber">Número da página, a partir de 1.</param>
/// <param name="Text">Texto bruto da página, ainda sem sanitização.</param>
public sealed record ExtractedPage(int PageNumber, string Text);

public sealed record ExtractedPdf(IReadOnlyList<ExtractedPage> Pages);
