using System.Security.Cryptography;
using System.Text;
using RagApi.Application.Domain;

namespace RagApi.IntegrationTests.Infrastructure;

internal static class TestData
{
    /// <summary>
    /// Vetor da base canônica (1 na posição <paramref name="axis"/>, 0 no resto). Eixos diferentes são
    /// ortogonais (similaridade 0), o que deixa a ordem da busca previsível e isola os testes entre si.
    /// </summary>
    public static float[] Axis(int axis, float weight = 1f)
    {
        var vector = new float[EmbeddingSpec.Dimensions];
        vector[axis] = weight;
        return vector;
    }

    public static float[] Mix(int axisA, int axisB)
    {
        var vector = Axis(axisA);
        vector[axisB] = 1f;
        return vector;
    }

    public static string UniqueSha256() =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString())));

    /// <summary>Documento com um chunk por embedding informado, todos na página 1.</summary>
    public static (Document Document, List<Chunk> Chunks) DocumentWithChunks(
        string fileName,
        string sha256,
        params float[][] embeddings)
    {
        var document = Document.Create(fileName, sha256, pageCount: 1, chunkCount: embeddings.Length, DateTimeOffset.UtcNow);
        var chunks = embeddings
            .Select((embedding, index) => Chunk.Create(document.Id, 1, index, $"trecho {index}", 2, embedding))
            .ToList();

        return (document, chunks);
    }
}
