using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace RagApi.Api;

internal static class ForwardedHeadersExtensions
{
    /// <summary>Chave em que o host lê <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c> (o prefixo sai ao carregar).</summary>
    public const string FrameworkSwitch = "FORWARDEDHEADERS_ENABLED";

    public static IServiceCollection AddTrustedForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        // Esse atalho do framework liga o middleware com as listas limpas, ou seja, confiando em qualquer origem (I10).
        // Mesma comparação do framework ("true" sem diferenciar maiúsculas); outros valores ele ignora.
        if (string.Equals(configuration[FrameworkSwitch], "true", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "ASPNETCORE_FORWARDEDHEADERS_ENABLED confia em qualquer origem para o X-Forwarded-For. "
                + "Remova-a e declare o proxy em Network:KnownProxies ou Network:KnownNetworks.");
        }

        services.AddOptions<NetworkOptions>()
            .Bind(configuration.GetSection(NetworkOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<NetworkOptions>>((forwarded, network) =>
            {
                // Só o IP do cliente. Host e Proto ficam de fora: o NGINX repassa o Host original, que o AllowedHosts filtra
                // (só o domínio em produção; "*" em dev), e nada depende do esquema, porque o TLS termina no NGINX.
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
                forwarded.ForwardLimit = 1;

                // Os padrões (loopback) saem: só confia no que a configuração declarar.
                forwarded.KnownProxies.Clear();
                forwarded.KnownIPNetworks.Clear();
                foreach (var proxy in network.Value.Proxies)
                {
                    forwarded.KnownProxies.Add(IPAddress.Parse(proxy));
                }

                foreach (var cidr in network.Value.Networks)
                {
                    forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
                }
            });

        return services;
    }

    /// <summary>Primeiro middleware: o IP corrigido vale para o rate limiter e para os logs.</summary>
    public static WebApplication UseTrustedForwardedHeaders(this WebApplication app)
    {
        if (app.Services.GetRequiredService<IOptions<NetworkOptions>>().Value.HasTrustedProxies)
        {
            app.UseForwardedHeaders();
        }
        else if (app.Environment.IsProduction())
        {
            app.Logger.LogWarning(
                "Nenhum proxy confiável em Network:*. Atrás do NGINX, todos os clientes dividem o mesmo limite por IP.");
        }

        return app;
    }
}
