using RagApi.Application.Ingestion;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace RagApi.Infrastructure.Pdf;

/// <summary>
/// Extração de texto por página com PdfPig. Toda falha do parser vira <see cref="PdfRejectedException"/>
/// com motivo fixo, sem a mensagem original (invariante I7). Roda só dentro do processo worker
/// (<see cref="Worker.PdfWorker"/>), nunca no processo da API (I13).
/// </summary>
internal sealed class PdfPigTextExtractor(long maxDecodedBytes = PdfPigTextExtractor.DefaultMaxDecodedBytes)
{
    /// <summary>
    /// Orçamento de bytes descomprimidos por documento (32 MB), somando todos os streams. Um PDF de texto de
    /// 100 páginas decodifica poucos MB; o teto existe porque o parse amplifica cada byte em objetos (2 uploads
    /// simultâneos dentro de <c>mem_limit: 1g</c>).
    /// </summary>
    public const long DefaultMaxDecodedBytes = 32L * 1024 * 1024;

    public ExtractedPdf Extract(ReadOnlyMemory<byte> pdf, PdfExtractionLimits limits)
    {
        // Modo estrito: o modo tolerante varre PDFs quebrados por força bruta, o caminho caro com entrada maliciosa.
        var options = new ParsingOptions
        {
            UseLenientParsing = false,
            FilterProvider = new BoundedFilterProvider(maxDecodedBytes),
        };

        try
        {
            using var document = PdfDocument.Open(pdf, options);

            if (document.IsEncrypted)
            {
                throw new PdfRejectedException(PdfRejectionReason.Encrypted);
            }

            // A contagem vem da árvore de páginas (parse estrutural); o conteúdo das páginas ainda não foi lido.
            if (document.NumberOfPages > limits.MaxPages)
            {
                throw new PdfRejectedException(PdfRejectionReason.TooManyPages);
            }

            // Antes de qualquer GetPage: streams sem filtro repetidos e forms aninhados não passam pelo filtro.
            PdfStructureGuard.EnsureWithinBudget(document, maxDecodedBytes);

            var pages = new List<ExtractedPage>(document.NumberOfPages);
            long totalChars = 0;

            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                var text = ContentOrderTextExtractor.GetText(document.GetPage(number));

                totalChars += text.Length;
                if (totalChars > limits.MaxExtractedChars)
                {
                    throw new PdfRejectedException(PdfRejectionReason.TooMuchText);
                }

                pages.Add(new ExtractedPage(number, text));
            }

            return new ExtractedPdf(pages);
        }
        catch (PdfRejectedException)
        {
            throw;
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new PdfRejectedException(PdfRejectionReason.Encrypted);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // O PdfPig pode embrulhar a exceção do filtro; procura a causa na cadeia.
            var reason = HasInner<DecodedStreamTooLargeException>(ex) ? PdfRejectionReason.DecompressionLimit
                : HasInner<UnsupportedFilterException>(ex) ? PdfRejectionReason.UnsupportedEncoding
                : PdfRejectionReason.Malformed;

            throw new PdfRejectedException(reason);
        }
    }

    private static bool HasInner<T>(Exception exception)
        where T : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is T)
            {
                return true;
            }
        }

        return false;
    }
}
