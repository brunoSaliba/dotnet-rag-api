using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RagApi.Application.Abstractions;
using RagApi.Application.Domain;
using RagApi.Infrastructure.Persistence;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Persistence;

[Collection("api")]
public sealed class DocumentRepositoryTests(PostgresApiFixture fixture)
{
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Add_list_and_delete_cascades_to_chunks()
    {
        var (document, chunks) = TestData.DocumentWithChunks("contrato.pdf", TestData.UniqueSha256(), TestData.Axis(10), TestData.Axis(11));

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await Repository(scope).AddAsync(document, chunks, Ct);
        }

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var repository = Repository(scope);
            var listed = await repository.ListAsync(Ct);
            Assert.Contains(listed, d => d.Id == document.Id && d.ChunkCount == 2);

            Assert.True(await repository.DeleteAsync(document.Id, Ct));
            Assert.False(await repository.DeleteAsync(document.Id, Ct));

            var db = scope.ServiceProvider.GetRequiredService<RagDbContext>();
            Assert.False(await db.Chunks.AnyAsync(c => c.DocumentId == document.Id, Ct));
        }
    }

    [Fact]
    public async Task Search_returns_top_k_ordered_by_cosine_similarity()
    {
        // Eixos 100/101 são exclusivos deste teste: chunks de outros testes têm similaridade 0 com a consulta.
        var (document, chunks) = TestData.DocumentWithChunks(
            "manual.pdf",
            TestData.UniqueSha256(),
            TestData.Axis(101),            // ortogonal à consulta: score 0
            TestData.Axis(100),            // mesma direção: score 1
            TestData.Mix(100, 101));       // 45 graus: score ~0,707

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var repository = Repository(scope);
        await repository.AddAsync(document, chunks, Ct);

        var results = await repository.SearchAsync(TestData.Axis(100, weight: 3f), topK: 2, Ct);

        Assert.Equal(2, results.Count);
        Assert.Equal([chunks[1].Id, chunks[2].Id], results.Select(r => r.ChunkId));
        Assert.All(results, r => Assert.Equal(document.Id, r.DocumentId));
        Assert.Equal("manual.pdf", results[0].FileName);
        Assert.Equal(1, results[0].PageNumber);
        Assert.Equal(1.0, results[0].Score, precision: 5);
        Assert.Equal(Math.Sqrt(0.5), results[1].Score, precision: 5);
    }

    [Fact]
    public async Task Add_with_existing_hash_throws_duplicate_with_existing_id()
    {
        var sha = TestData.UniqueSha256();
        var (first, firstChunks) = TestData.DocumentWithChunks("a.pdf", sha, TestData.Axis(20));
        var (second, secondChunks) = TestData.DocumentWithChunks("b.pdf", sha, TestData.Axis(21));

        // Dois DbContext diferentes, sem pré-checagem: a duplicidade vem do índice único (Postgres 23505).
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await Repository(scope).AddAsync(first, firstChunks, Ct);
        }

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var exception = await Assert.ThrowsAsync<DuplicateDocumentException>(
                () => Repository(scope).AddAsync(second, secondChunks, Ct));

            Assert.Equal(first.Id, exception.ExistingDocumentId);

            var db = scope.ServiceProvider.GetRequiredService<RagDbContext>();
            Assert.False(await db.Documents.AnyAsync(d => d.Id == second.Id, Ct));
            Assert.False(await db.Chunks.AnyAsync(c => c.DocumentId == second.Id, Ct));
        }
    }

    private static IDocumentRepository Repository(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IDocumentRepository>();
}
