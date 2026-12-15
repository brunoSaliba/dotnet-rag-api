using RagApi.Application.Domain;

namespace RagApi.Application.Abstractions;

/// <summary>Porta de persistência: a Application não conhece EF Core nem pgvector.</summary>
public interface IDocumentRepository
{
    /// <summary>Limite de <c>topK</c>: acima do <c>hnsw.ef_search</c> padrão (40) o índice devolveria menos resultados.</summary>
    const int MaxTopK = 40;

    Task<Guid?> FindIdBySha256Async(string sha256, CancellationToken cancellationToken);

    /// <summary>Grava o documento e os chunks de forma atômica.</summary>
    /// <exception cref="DuplicateDocumentException">Já existe documento com o mesmo hash.</exception>
    Task AddAsync(Document document, IReadOnlyList<Chunk> chunks, CancellationToken cancellationToken);

    Task<IReadOnlyList<Document>> ListAsync(CancellationToken cancellationToken);

    Task<Document?> GetAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Remove o documento e, em cascata, os chunks. Retorna <c>false</c> se não existir.</summary>
    Task<bool> DeleteAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Os <paramref name="topK"/> chunks mais próximos da pergunta por distância cosseno.</summary>
    Task<IReadOnlyList<ChunkSearchResult>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        int topK,
        CancellationToken cancellationToken);
}

/// <param name="Score">Similaridade cosseno (1 = mesma direção; 0 = sem relação).</param>
public sealed record ChunkSearchResult(
    Guid ChunkId,
    Guid DocumentId,
    string FileName,
    int PageNumber,
    int ChunkIndex,
    string Content,
    double Score);
