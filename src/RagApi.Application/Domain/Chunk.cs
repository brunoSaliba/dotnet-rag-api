namespace RagApi.Application.Domain;

/// <summary>Um trecho de um documento, com a página de origem e o embedding usado na busca.</summary>
public sealed class Chunk
{
    private Chunk()
    {
        // Usado pelo EF Core na materialização.
    }

    public Guid Id { get; private set; }

    public Guid DocumentId { get; private set; }

    /// <summary>Página de origem, começando em 1 (é o que aparece na citação).</summary>
    public int PageNumber { get; private set; }

    /// <summary>Posição do chunk dentro do documento, começando em 0.</summary>
    public int ChunkIndex { get; private set; }

    public string Content { get; private set; } = string.Empty;

    public int TokenCount { get; private set; }

    public ReadOnlyMemory<float> Embedding { get; private set; }

    public static Chunk Create(
        Guid documentId,
        int pageNumber,
        int chunkIndex,
        string content,
        int tokenCount,
        ReadOnlyMemory<float> embedding)
    {
        if (documentId == Guid.Empty)
        {
            throw new ArgumentException("O documento é obrigatório.", nameof(documentId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(pageNumber, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(chunkIndex);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(tokenCount, 1);
        EmbeddingSpec.EnsureValid(embedding, nameof(embedding));

        return new Chunk
        {
            Id = Guid.CreateVersion7(),
            DocumentId = documentId,
            PageNumber = pageNumber,
            ChunkIndex = chunkIndex,
            Content = content,
            TokenCount = tokenCount,
            // Cópia defensiva: quem chamou não consegue alterar o vetor depois.
            Embedding = embedding.ToArray(),
        };
    }
}
