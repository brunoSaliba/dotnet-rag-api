using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace RagApi.Api.Auth;

/// <summary>Uma chave reconhecida: o id (para logs e rate limit) e os escopos. Nunca o valor.</summary>
public sealed record ApiKeyIdentity(string Id, IReadOnlyList<string> Scopes);

/// <summary>
/// Verifica a chave recebida contra os hashes configurados (D31). Compara digests SHA-256 e percorre todas as chaves,
/// sem saída antecipada (I30). Comparar digests já não vaza nada útil da chave; o <c>FixedTimeEquals</c> é defesa em
/// profundidade.
/// </summary>
public sealed class ApiKeyVerifier
{
    /// <summary>Chaves geradas têm 47 caracteres; acima disto nem calcula o hash.</summary>
    public const int MaxKeyLength = 256;

    private readonly (byte[] Hash, ApiKeyIdentity Identity)[] _keys;

    public ApiKeyVerifier(IOptions<ApiKeyOptions> options) =>
        _keys = [.. options.Value.ApiKeys.Select(key =>
            (Convert.FromHexString(key.Hash), new ApiKeyIdentity(key.Id, [.. key.Scopes.Distinct(StringComparer.Ordinal)])))];

    public ApiKeyIdentity? Verify(string? presented)
    {
        // O tamanho não é segredo; limitar evita hash de cabeçalhos enormes.
        if (string.IsNullOrEmpty(presented) || presented.Length > MaxKeyLength)
        {
            return null;
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(presented), digest);

        ApiKeyIdentity? match = null;
        foreach (var (hash, identity) in _keys)
        {
            if (CryptographicOperations.FixedTimeEquals(digest, hash))
            {
                match = identity;
            }
        }

        return match;
    }

    /// <summary>SHA-256 em hex minúsculo, o formato de <c>Auth:ApiKeys:N:Hash</c>.</summary>
    public static string HashOf(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
