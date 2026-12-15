using System.Security.Cryptography;
using Microsoft.Extensions.AI;
using RagApi.Application.Abstractions;
using RagApi.Application.Ai;
using RagApi.Application.Domain;

namespace RagApi.Application.Ingestion;

/// <summary>Limites da ingestão que vêm de configuração (<c>Rag:Upload</c> e <c>Ai</c>).</summary>
public sealed record IngestionSettings(int MaxChunksPerDocument, int EmbeddingBatchSize);

/// <summary>
/// Caso de uso de ingestão: hash e duplicado → extração → sanitização → chunking → teto de chunks → embeddings em
/// lotes → gravação em uma transação. Nada é gravado antes de todos os embeddings (I18).
/// </summary>
public sealed class DocumentIngestionService(
    IDocumentRepository repository,
    IPdfTextExtractor extractor,
    PdfExtractionLimits limits,
    TokenChunker chunker,
    IEmbeddingGenerator<string, Embedding<float>> embeddings,
    IngestionSettings settings,
    TimeProvider timeProvider)
{
    public async Task<Document> IngestAsync(string? fileName, ReadOnlyMemory<byte> pdf, CancellationToken cancellationToken)
    {
        // Antes do parse: o mesmo arquivo não paga extração nem embeddings duas vezes (I17).
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(pdf.Span));
        var existingId = await repository.FindIdBySha256Async(sha256, cancellationToken);
        if (existingId is not null)
        {
            throw new DuplicateDocumentException(existingId.Value);
        }

        var extracted = await extractor.ExtractAsync(pdf, limits, cancellationToken);
        var pages = extracted.Pages
            .Select(page => page with { Text = TextSanitizer.SanitizeText(page.Text) })
            .ToList();

        var chunks = chunker.Chunk(pages, cancellationToken);
        if (chunks.Count == 0)
        {
            // PDF escaneado (só imagem) cai aqui: não há OCR.
            throw new PdfRejectedException(PdfRejectionReason.NoExtractableText);
        }

        if (chunks.Count > settings.MaxChunksPerDocument)
        {
            throw new PdfRejectedException(PdfRejectionReason.TooManyChunks);
        }

        var vectors = await EmbedAsync(chunks, cancellationToken);

        var document = Document.Create(
            TextSanitizer.SanitizeFileName(fileName), sha256, extracted.Pages.Count, chunks.Count, timeProvider.GetUtcNow());
        var rows = chunks
            .Select((chunk, i) => Chunk.Create(document.Id, chunk.PageNumber, chunk.ChunkIndex, chunk.Content, chunk.TokenCount, vectors[i]))
            .ToList();

        await repository.AddAsync(document, rows, cancellationToken);
        return document;
    }

    private async Task<List<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<TextChunk> chunks, CancellationToken cancellationToken)
    {
        var vectors = new List<ReadOnlyMemory<float>>(chunks.Count);
        foreach (var batch in chunks.Chunk(settings.EmbeddingBatchSize))
        {
            var result = await embeddings.GenerateAsync(batch.Select(chunk => chunk.Content), cancellationToken: cancellationToken);

            // A resposta do provedor não é confiável quanto ao formato: quantidade e dimensão são conferidas.
            if (result.Count != batch.Length)
            {
                throw new AiProviderException(AiFailure.Unavailable);
            }

            foreach (var embedding in result)
            {
                try
                {
                    EmbeddingSpec.EnsureValid(embedding.Vector, nameof(embedding));
                }
                catch (ArgumentException)
                {
                    throw new AiProviderException(AiFailure.Unavailable);
                }

                vectors.Add(embedding.Vector);
            }
        }

        return vectors;
    }
}
