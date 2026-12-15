using System.ComponentModel.DataAnnotations;

namespace RagApi.Application.Ai;

/// <summary>
/// Preço por milhão de tokens, em US$, para o custo <b>estimado</b> nos logs (D22 da FEAT-008). Os padrões são os
/// preços públicos de <c>text-embedding-3-small</c> e <c>gpt-4o-mini</c>; outro modelo ou o Azure pedem ajuste.
/// </summary>
public sealed class AiPricingOptions
{
    public const string SectionName = "Ai:Pricing";

    [Range(typeof(decimal), "0", "1000")]
    public decimal EmbeddingPerMillionTokens { get; set; } = 0.02m;

    [Range(typeof(decimal), "0", "1000")]
    public decimal ChatInputPerMillionTokens { get; set; } = 0.15m;

    [Range(typeof(decimal), "0", "1000")]
    public decimal ChatOutputPerMillionTokens { get; set; } = 0.60m;

    /// <summary>Custo de uma chamada; nulo quando o provedor não informou tokens (nunca zero inventado).</summary>
    public static decimal? Cost(long? tokens, decimal pricePerMillion) =>
        tokens is { } count ? count * pricePerMillion / 1_000_000m : null;

    public decimal? ChatCost(long? inputTokens, long? outputTokens) =>
        inputTokens is null && outputTokens is null
            ? null
            : (Cost(inputTokens, ChatInputPerMillionTokens) ?? 0m) + (Cost(outputTokens, ChatOutputPerMillionTokens) ?? 0m);
}
