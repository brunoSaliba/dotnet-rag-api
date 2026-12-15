using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RagApi.Infrastructure.Persistence;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Persistence;

[Collection("api")]
public sealed class SchemaTests(PostgresApiFixture fixture)
{
    [Fact]
    public async Task Migration_creates_vector_extension_unique_hash_and_hnsw_index()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RagDbContext>();
        var ct = TestContext.Current.CancellationToken;

        var extensions = await db.Database
            .SqlQuery<string>($"SELECT extname AS \"Value\" FROM pg_extension")
            .ToListAsync(ct);

        var indexes = await db.Database
            .SqlQuery<string>($"SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename IN ('documents', 'chunks')")
            .ToListAsync(ct);

        Assert.Contains("vector", extensions);
        Assert.Contains(indexes, i => i.Contains("ix_documents_sha256", StringComparison.Ordinal) && i.StartsWith("CREATE UNIQUE", StringComparison.Ordinal));
        Assert.Contains(indexes, i => i.Contains("USING hnsw (embedding vector_cosine_ops)", StringComparison.Ordinal));
    }
}
