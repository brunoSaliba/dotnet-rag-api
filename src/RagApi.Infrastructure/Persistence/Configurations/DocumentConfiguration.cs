using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RagApi.Application.Domain;

namespace RagApi.Infrastructure.Persistence.Configurations;

internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    /// <summary>Nome usado para reconhecer a violação de unicidade do hash (Postgres 23505).</summary>
    public const string Sha256UniqueIndex = "ix_documents_sha256";

    public void Configure(EntityTypeBuilder<Document> builder)
    {
        builder.ToTable("documents");

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(d => d.FileName).HasColumnName("file_name").HasMaxLength(Document.MaxFileNameLength).IsRequired();
        builder.Property(d => d.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(d => d.PageCount).HasColumnName("page_count");
        builder.Property(d => d.ChunkCount).HasColumnName("chunk_count");
        builder.Property(d => d.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(d => d.Sha256).IsUnique().HasDatabaseName(Sha256UniqueIndex);

        // Sem navegação no domínio; a relação existe só no modelo do EF. Apagar o documento apaga os chunks.
        builder.HasMany<Chunk>()
            .WithOne()
            .HasForeignKey(c => c.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
