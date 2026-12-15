using System.Net;
using System.Net.Sockets;

namespace RagApi.Api;

/// <summary>Chave de partição do rate limit por cliente (AC-R4 da FEAT-008).</summary>
public static class ClientIp
{
    /// <summary>Sem IP, todos dividem esta partição, que continua limitada (I21: sem IP não é sem limite).</summary>
    public const string Unknown = "unknown";

    /// <summary>
    /// IPv4 mapeado em IPv6 (como o Kestrel em <c>[::]</c> entrega clientes IPv4) volta a ser IPv4; IPv4 usa o
    /// endereço inteiro; IPv6 é agrupado por /64, o prefixo que um único cliente costuma controlar (D23).
    /// </summary>
    public static string PartitionKey(IPAddress? address)
    {
        if (address is null)
        {
            return Unknown;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }
}
