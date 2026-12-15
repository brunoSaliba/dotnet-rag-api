using System.ComponentModel.DataAnnotations;

namespace RagApi.Application.Ai;

/// <summary>
/// Provedor de IA (<c>Ai</c>), validado no startup. É classe, não record: o ToString de um record imprimiria a chave.
/// As mensagens de validação nunca ecoam valores (I7).
/// </summary>
public sealed class AiOptions : IValidatableObject
{
    public const string SectionName = "Ai";
    public const string OpenAI = "OpenAI";
    public const string AzureOpenAI = "AzureOpenAI";

    public string Provider { get; set; } = OpenAI;

    /// <summary>Só por variável de ambiente, user-secrets ou Compose secret; nunca no repositório.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Só no Azure: <c>https://&lt;recurso&gt;.openai.azure.com</c>, sem caminho (o <c>/openai/v1/</c> é acrescentado).</summary>
    public string? Endpoint { get; set; }

    /// <summary>Modelo (OpenAI) ou deployment (Azure). Precisa ser <c>text-embedding-3-*</c>: o ada-002 não aceita dimensões.</summary>
    [Required(AllowEmptyStrings = false)]
    public string EmbeddingModel { get; set; } = "text-embedding-3-small";

    [Range(1, 256)]
    public int EmbeddingBatchSize { get; set; } = 64;

    [Range(1, 120)]
    public int AttemptTimeoutSeconds { get; set; } = 15;

    [Range(1, 300)]
    public int TotalTimeoutSeconds { get; set; } = 30;

    /// <summary>O handler de resiliência exige ao menos 1.</summary>
    [Range(1, 5)]
    public int MaxRetries { get; set; } = 2;

    /// <summary>Base do backoff exponencial com jitter; os testes usam um valor pequeno.</summary>
    [Range(1, 30_000)]
    public int RetryBaseDelayMilliseconds { get; set; } = 1000;

    /// <summary>Modelo de chat (no Azure, o nome do deployment). D16 da FEAT-007.</summary>
    [Required(AllowEmptyStrings = false)]
    public string ChatModel { get; set; } = "gpt-4o-mini";

    [Range(50, 4000)]
    public int ChatMaxOutputTokens { get; set; } = 800;

    /// <summary>Nulo = não enviar (modelos de raciocínio recusam <c>temperature</c>).</summary>
    [Range(0.0, 2.0)]
    public float? ChatTemperature { get; set; } = 0f;

    [Range(1, 120)]
    public int ChatAttemptTimeoutSeconds { get; set; } = 25;

    [Range(1, 300)]
    public int ChatTotalTimeoutSeconds { get; set; } = 40;

    /// <summary>O handler de resiliência exige ao menos 1.</summary>
    [Range(1, 5)]
    public int ChatMaxRetries { get; set; } = 1;

    public bool IsAzure => string.Equals(Provider, AzureOpenAI, StringComparison.Ordinal);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Provider is not (OpenAI or AzureOpenAI))
        {
            yield return new ValidationResult($"{nameof(Provider)} deve ser {OpenAI} ou {AzureOpenAI}.", [nameof(Provider)]);
        }

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            yield return new ValidationResult($"{nameof(ApiKey)} é obrigatória (variável Ai__ApiKey, user-secrets ou Compose secret).", [nameof(ApiKey)]);
        }

        if (TotalTimeoutSeconds < AttemptTimeoutSeconds)
        {
            yield return new ValidationResult($"{nameof(TotalTimeoutSeconds)} deve ser maior ou igual a {nameof(AttemptTimeoutSeconds)}.", [nameof(TotalTimeoutSeconds)]);
        }

        if (ChatTotalTimeoutSeconds < ChatAttemptTimeoutSeconds)
        {
            yield return new ValidationResult($"{nameof(ChatTotalTimeoutSeconds)} deve ser maior ou igual a {nameof(ChatAttemptTimeoutSeconds)}.", [nameof(ChatTotalTimeoutSeconds)]);
        }

        if (IsAzure && !IsValidAzureEndpoint(Endpoint))
        {
            // I19: destino de saída só da configuração, https, sem credenciais, query ou caminho embutidos.
            yield return new ValidationResult(
                $"{nameof(Endpoint)} do Azure deve ser uma URI https absoluta, sem usuário, query ou caminho.", [nameof(Endpoint)]);
        }
    }

    private static bool IsValidAzureEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && uri.AbsolutePath == "/";
}
