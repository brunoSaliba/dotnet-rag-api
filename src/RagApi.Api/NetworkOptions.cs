using System.ComponentModel.DataAnnotations;
using System.Net;

namespace RagApi.Api;

/// <summary>
/// Proxies confiáveis para o <c>X-Forwarded-For</c> (I10, D21): vazio por padrão, e então vale o IP da conexão.
/// No deploy padrão, o NGINX do host chega pelo gateway da rede do compose (<c>172.30.80.1</c>).
/// </summary>
public sealed class NetworkOptions : IValidatableObject
{
    public const string SectionName = "Network";

    public List<string> KnownProxies { get; set; } = [];

    /// <summary>Redes em CIDR. Larga demais (ex.: <c>0.0.0.0/0</c>) desliga o I10: qualquer um forja o IP.</summary>
    public List<string> KnownNetworks { get; set; } = [];

    /// <summary>Itens vazios são ignorados: o compose passa <c>TRUSTED_PROXY</c> vazio quando não há proxy.</summary>
    public IEnumerable<string> Proxies => KnownProxies.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim());

    public IEnumerable<string> Networks => KnownNetworks.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim());

    public bool HasTrustedProxies => Proxies.Any() || Networks.Any();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Forma canônica: o TryParse aceita "172.30.80" (vira 172.30.0.80) e "1" (0.0.0.1); um erro de digitação
        // viraria um proxy confiável silencioso.
        foreach (var proxy in Proxies.Where(p => !IPAddress.TryParse(p, out var ip) || !string.Equals(ip.ToString(), p, StringComparison.OrdinalIgnoreCase)))
        {
            yield return new ValidationResult($"Network:KnownProxies tem um IP inválido: '{proxy}'.", [nameof(KnownProxies)]);
        }

        // Rede ampla demais desliga o I10 (com 0.0.0.0/0, qualquer um forja o IP): no mínimo /16 (IPv4) ou /48 (IPv6).
        foreach (var network in Networks.Where(n => !IPNetwork.TryParse(n, out var parsed) || parsed.PrefixLength < MinimumPrefix(parsed)))
        {
            yield return new ValidationResult(
                $"Network:KnownNetworks tem um CIDR inválido ou amplo demais (mínimo /16 em IPv4, /48 em IPv6): '{network}'.",
                [nameof(KnownNetworks)]);
        }
    }

    private static int MinimumPrefix(IPNetwork network) =>
        network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 48 : 16;
}
