using System.ComponentModel.DataAnnotations;

namespace RagApi.Api;

/// <summary>Limites por cliente (<c>Rag:RateLimit</c>), em requisições por minuto, por token bucket (D20).</summary>
public sealed class RateLimitOptions : IValidatableObject
{
    public const string SectionName = "Rag:RateLimit";

    /// <summary>Limite geral: todo endpoint, exceto health e os endpoints de IA (que têm o próprio, mais estrito).</summary>
    [Range(1, 10_000)]
    public int RequestsPerMinute { get; set; } = 120;

    [Range(1, 10_000)]
    public int AskPerMinute { get; set; } = 10;

    [Range(1, 10_000)]
    public int UploadsPerMinute { get; set; } = 5;

    /// <summary>
    /// Os endpoints de IA ficam só com o limite deles; sem esta regra, um limite de IA maior que o geral daria a esses
    /// endpoints mais requisições que a qualquer outro (I6).
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (AskPerMinute > RequestsPerMinute || UploadsPerMinute > RequestsPerMinute)
        {
            yield return new ValidationResult(
                "Rag:RateLimit:AskPerMinute e UploadsPerMinute não podem passar de RequestsPerMinute.",
                [nameof(AskPerMinute), nameof(UploadsPerMinute)]);
        }
    }
}
