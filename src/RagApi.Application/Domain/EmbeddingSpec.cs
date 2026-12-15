namespace RagApi.Application.Domain;

/// <summary>
/// Regras de um embedding válido. A dimensão é fixada pela coluna <c>vector(1536)</c>
/// (modelo padrão text-embedding-3-small); trocar de modelo exige nova migration.
/// </summary>
public static class EmbeddingSpec
{
    public const int Dimensions = 1536;

    public static void EnsureValid(ReadOnlyMemory<float> embedding, string paramName)
    {
        var span = embedding.Span;

        if (span.Length != Dimensions)
        {
            throw new ArgumentException($"O embedding deve ter {Dimensions} dimensões (recebido: {span.Length}).", paramName);
        }

        var hasNonZero = false;
        foreach (var value in span)
        {
            // pgvector rejeita NaN/Infinity, e um vetor zero tornaria a similaridade cosseno indefinida.
            if (!float.IsFinite(value))
            {
                throw new ArgumentException("O embedding contém valores não finitos.", paramName);
            }

            hasNonZero |= value != 0f;
        }

        if (!hasNonZero)
        {
            throw new ArgumentException("O embedding não pode ser o vetor zero.", paramName);
        }
    }
}
