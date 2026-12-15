using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pgvector;
using RagApi.Application.Domain;

namespace RagApi.Infrastructure.Persistence.Configurations;

internal sealed class ChunkConfiguration : IEntityTypeConfiguration<Chunk>
{
    public void Configure(EntityTypeBuilder<Chunk> builder)
    {
        builder.ToTable("chunks");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(c => c.DocumentId).HasColumnName("document_id");
        builder.Property(c => c.PageNumber).HasColumnName("page_number");
        builder.Property(c => c.ChunkIndex).HasColumnName("chunk_index");
        builder.Property(c => c.Content).HasColumnName("content").IsRequired();
        builder.Property(c => c.TokenCount).HasColumnName("token_count");

        // O domínio usa ReadOnlyMemory<float>; só a Infrastructure conhece o tipo Vector do pgvector.
        builder.Property(c => c.Embedding)
            .HasColumnName("embedding")
            .HasColumnType($"vector({EmbeddingSpec.Dimensions})")
            .HasConversion(EmbeddingConverter, EmbeddingComparer)
            .IsRequired();

        // HNSW: índice em grafo para busca aproximada de vizinhos. vector_cosine_ops casa com o operador <=>.
        builder.HasIndex(c => c.Embedding)
            .HasMethod("hnsw")
            .HasOperators("vector_cosine_ops")
            .HasDatabaseName("ix_chunks_embedding_hnsw");

        builder.HasIndex(c => new { c.DocumentId, c.ChunkIndex }).IsUnique().HasDatabaseName("ix_chunks_document_id_chunk_index");
    }

    private static readonly ValueConverter<ReadOnlyMemory<float>, Vector> EmbeddingConverter =
        new(memory => new Vector(memory), vector => vector.Memory);

    // O comparador padrão de ReadOnlyMemory compara referência; aqui a comparação é pelo conteúdo.
    private static readonly ValueComparer<ReadOnlyMemory<float>> EmbeddingComparer =
        new(
            (left, right) => EmbeddingEquality.AreEqual(left, right),
            memory => EmbeddingEquality.GetHashCode(memory),
            memory => EmbeddingEquality.Snapshot(memory));
}

internal static class EmbeddingEquality
{
    public static bool AreEqual(ReadOnlyMemory<float> left, ReadOnlyMemory<float> right) =>
        left.Span.SequenceEqual(right.Span);

    public static int GetHashCode(ReadOnlyMemory<float> memory)
    {
        var hash = new HashCode();
        hash.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(memory.Span));
        return hash.ToHashCode();
    }

    public static ReadOnlyMemory<float> Snapshot(ReadOnlyMemory<float> memory) => memory.ToArray();
}
