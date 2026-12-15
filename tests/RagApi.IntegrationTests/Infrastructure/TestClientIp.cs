using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>
/// O TestServer não tem IP de conexão. Este filtro (só nos testes) o define a partir de um header, antes de todo o
/// pipeline da API, como faria uma conexão real.
/// </summary>
internal sealed class TestClientIp : IStartupFilter
{
    public const string Header = "X-Test-Connection-Ip";

    public static void Register(IServiceCollection services) => services.AddSingleton<IStartupFilter, TestClientIp>();

    public static HttpRequestMessage Request(HttpMethod method, string uri, string connectionIp, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Add(Header, connectionIp);
        return request;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var ip))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                context.Request.Headers.Remove(Header);
            }

            return nextMiddleware(context);
        });
        next(app);
    };
}
