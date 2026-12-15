using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;
using RagApi.Application.Abstractions;
using RagApi.Application.Domain;
using RagApi.Infrastructure.Persistence.Configurations;

namespace RagApi.Infrastructure.Persistence;

internal sealed class DocumentRepository(RagDbContext db) : IDocumentRepository
{
    public async Task<Guid?> FindIdBySha256Async(string sha256, CancellationToken cancellationToken)
    {
        var normalized = sha256.ToLowerInvariant();

        return await db.Documents
            .AsNoTracking()
            .Where(d => d.Sha256 == normalized)
            .Select(d => (Guid?)d.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task AddAsync(Document document, IReadOnlyList<Chunk> chunks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(chunks);

        if (chunks.Count != document.ChunkCount || chunks.Any(c => c.DocumentId != document.Id))
        {
            throw new ArgumentException("Os chunks não correspondem ao documento.", nameof(chunks));
        }

        db.Documents.Add(document);
        db.Chunks.AddRange(chunks);

        try
        {
            // Um único SaveChanges roda numa transação: grava tudo ou nada.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateSha256(ex))
        {
            // Sem pré-checagem aqui: o índice único é a garantia, inclusive com dois uploads simultâneos.
            db.ChangeTracker.Clear();

            var existingId = await FindIdBySha256Async(document.Sha256, cancellationToken);
            if (existingId is null)
            {
                // O documento existente foi removido entre a violação e a consulta: devolve o erro original.
                throw;
            }

            throw new DuplicateDocumentException(existingId.Value);
        }
        finally
        {
            // Sucesso ou falha, nada fica rastreado no contexto do escopo (nem os snapshots dos embeddings).
            db.ChangeTracker.Clear();
        }
    }

    public async Task<IReadOnlyList<Document>> ListAsync(CancellationToken cancellationToken) =>
        await db.Documents
            .AsNoTracking()
            .OrderByDescending(d => d.CreatedAt)
            .ThenByDescending(d => d.Id)
            .ToListAsync(cancellationToken);

    public Task<Document?> GetAsync(Guid documentId, CancellationToken cancellationToken) =>
        db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

    public async Task<bool> DeleteAsync(Guid documentId, CancellationToken cancellationToken)
    {
        // DELETE direto no banco; os chunks saem pela FK ON DELETE CASCADE.
        var deleted = await db.Documents
            .Where(d => d.Id == documentId)
            .ExecuteDeleteAsync(cancellationToken);

        return deleted > 0;
    }

    public async Task<IReadOnlyList<ChunkSearchResult>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        int topK,
        CancellationToken cancellationToken)
    {
        EmbeddingSpec.EnsureValid(queryEmbedding, nameof(queryEmbedding));
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(topK, IDocumentRepository.MaxTopK);

        var query = new Vector(queryEmbedding);

        // SQL interpolado: o EF transforma {query} e {topK} em parâmetros (@p0, @p1), nunca em texto.
        // <=> é a distância cosseno do pgvector; ORDER BY por ela, ascendente, é o que usa o índice HNSW.
        var rows = await db.Database.SqlQuery<ChunkSearchRow>(
            $"""
            SELECT c.id AS "ChunkId",
                   c.document_id AS "DocumentId",
                   d.file_name AS "FileName",
                   c.page_number AS "PageNumber",
                   c.chunk_index AS "ChunkIndex",
                   c.content AS "Content",
                   c.embedding <=> {query} AS "Distance"
            FROM chunks c
            JOIN documents d ON d.id = c.document_id
            ORDER BY c.embedding <=> {query}
            LIMIT {topK}
            """)
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new ChunkSearchResult(
                r.ChunkId, r.DocumentId, r.FileName, r.PageNumber, r.ChunkIndex, r.Content, Score: 1 - r.Distance))
            .ToList();
    }

    private static bool IsDuplicateSha256(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: DocumentConfiguration.Sha256UniqueIndex,
        };

    private sealed class ChunkSearchRow
    {
        public Guid ChunkId { get; init; }

        public Guid DocumentId { get; init; }

        public string FileName { get; init; } = string.Empty;

        public int PageNumber { get; init; }

        public int ChunkIndex { get; init; }

        public string Content { get; init; } = string.Empty;

        public double Distance { get; init; }
    }
}
