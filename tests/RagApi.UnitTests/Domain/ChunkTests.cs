using RagApi.Application.Domain;

namespace RagApi.UnitTests.Domain;

public sealed class ChunkTests
{
    private static readonly Guid DocumentId = Guid.CreateVersion7();

    [Fact]
    public void Create_copies_the_embedding()
    {
        var embedding = Vector(1f);

        var chunk = Chunk.Create(DocumentId, pageNumber: 1, chunkIndex: 0, "texto", tokenCount: 1, embedding);
        embedding[0] = 42f;

        Assert.Equal(1f, chunk.Embedding.Span[0]);
    }

    public static TheoryData<int, int, string, float[]> InvalidChunks => new()
    {
        { 0, 0, "texto", Vector(1f) },                       // página começa em 1
        { 1, -1, "texto", Vector(1f) },                      // índice negativo
        { 1, 0, " ", Vector(1f) },                           // conteúdo vazio
        { 1, 0, "texto", new float[10] },                    // dimensão errada
        { 1, 0, "texto", new float[EmbeddingSpec.Dimensions] }, // vetor zero
        { 1, 0, "texto", Vector(float.NaN) },                // valor não finito
        { 1, 0, "texto", Vector(float.PositiveInfinity) },   // valor não finito
    };

    [Theory]
    [MemberData(nameof(InvalidChunks))]
    public void Create_rejects_invalid_input(int pageNumber, int chunkIndex, string content, float[] embedding)
    {
        Assert.ThrowsAny<ArgumentException>(
            () => Chunk.Create(DocumentId, pageNumber, chunkIndex, content, tokenCount: 1, embedding));
    }

    private static float[] Vector(float first)
    {
        var vector = new float[EmbeddingSpec.Dimensions];
        vector[0] = first;
        return vector;
    }
}
