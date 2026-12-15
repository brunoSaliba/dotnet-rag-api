using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using RagApi.Application.Ai;

namespace RagApi.Api;

/// <summary>
/// Falha do provedor de IA → 503 (indisponível) ou 504 (timeout), com título fixo: nada da exceção nem do provedor
/// chega à resposta (I7).
/// </summary>
internal sealed class AiProviderExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not AiProviderException aiFailure)
        {
            return false;
        }

        var (status, title) = aiFailure.Kind == AiFailure.Timeout
            ? (StatusCodes.Status504GatewayTimeout, "O provedor de IA não respondeu a tempo. Tente novamente.")
            : (StatusCodes.Status503ServiceUnavailable, "O provedor de IA está indisponível. Tente novamente em instantes.");

        httpContext.Response.StatusCode = status;
        var problem = new ProblemDetails { Status = status, Title = title };
        if (!await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem }))
        {
            // Nenhum writer aceita o Accept do cliente (ex.: text/plain): sem este fallback o 503/504 viraria 500.
            await httpContext.Response.WriteAsJsonAsync(problem, (JsonSerializerOptions?)null, "application/problem+json", cancellationToken);
        }

        return true;
    }
}
