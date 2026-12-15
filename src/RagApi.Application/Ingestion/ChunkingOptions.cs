using System.ComponentModel.DataAnnotations;

namespace RagApi.Application.Ingestion;

/// <summary>Tamanho e sobreposição dos chunks, em tokens (<c>Rag:Chunking</c>). Validado no startup.</summary>
public sealed class ChunkingOptions : IValidatableObject
{
    public const string SectionName = "Rag:Chunking";

    /// <summary>
    /// Teto 8000: margem até o limite de 8191 do modelo de embedding, porque a recontagem de um trecho pode passar a
    /// janela em até 6 tokens. Piso 100: com janelas minúsculas, 5M caracteres CJK viram ~11M chunks (~870 MB).
    /// </summary>
    [Range(100, 8000)]
    public int ChunkTokens { get; set; } = 500;

    [Range(0, 4000)]
    public int OverlapTokens { get; set; } = 75;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Overlap perto do tamanho do chunk faz o passo encolher até 1 token e o custo vira tokens × ChunkTokens.
        if (OverlapTokens > ChunkTokens / 2)
        {
            yield return new ValidationResult(
                $"{nameof(OverlapTokens)} deve ser no máximo metade de {nameof(ChunkTokens)}.",
                [nameof(OverlapTokens)]);
        }
    }
}
