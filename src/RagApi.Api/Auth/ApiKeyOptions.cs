using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace RagApi.Api.Auth;

/// <summary>
/// Chaves de API aceitas (<c>Auth:ApiKeys</c>, D30). Só o SHA-256 da chave fica na configuração, nunca o valor (I28).
/// Sem chave válida a API não sobe (I29, D35).
/// </summary>
public sealed partial class ApiKeyOptions : IValidatableObject
{
    public const string SectionName = "Auth";

    public List<ApiKeyEntry> ApiKeys { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ApiKeys.Count == 0)
        {
            yield return new ValidationResult(
                "Configure ao menos uma chave em Auth:ApiKeys (Id, Hash SHA-256 em hex e Scopes). Veja o README.",
                [nameof(ApiKeys)]);
            yield break;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ApiKeys.Count; i++)
        {
            var key = ApiKeys[i];
            var at = $"Auth:ApiKeys:{i}";

            // Sem ecoar o hash: a mensagem vai para o log do startup.
            if (key.Id is null || !IdPattern().IsMatch(key.Id))
            {
                yield return new ValidationResult($"{at}:Id precisa ter de 1 a 64 caracteres entre A-Z, a-z, 0-9, _ e -.");
            }
            else if (!ids.Add(key.Id))
            {
                yield return new ValidationResult($"{at}:Id repete o id de outra chave.");
            }

            if (key.Hash is null || !HashPattern().IsMatch(key.Hash))
            {
                yield return new ValidationResult($"{at}:Hash precisa ser o SHA-256 da chave em hex (64 caracteres), não a chave.");
            }
            else if (!hashes.Add(key.Hash))
            {
                yield return new ValidationResult($"{at}:Hash repete o de outra chave.");
            }

            if (key.Scopes.Count == 0 || key.Scopes.Any(scope => !ApiKeyScopes.All.Contains(scope)))
            {
                yield return new ValidationResult($"{at}:Scopes precisa ter ao menos um escopo entre: {string.Join(", ", ApiKeyScopes.All)}.");
            }
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9A-Fa-f]{64}$")]
    private static partial Regex HashPattern();
}

public sealed class ApiKeyEntry
{
    public string Id { get; set; } = "";

    /// <summary>SHA-256 da chave (UTF-8), em hex.</summary>
    public string Hash { get; set; } = "";

    public List<string> Scopes { get; set; } = [];
}

/// <summary>Escopos (D32): <c>read</c> consulta (listar, ler, perguntar); <c>write</c> altera o corpus (enviar, apagar).</summary>
public static class ApiKeyScopes
{
    public const string Read = "read";
    public const string Write = "write";

    public static readonly IReadOnlyList<string> All = [Read, Write];
}
