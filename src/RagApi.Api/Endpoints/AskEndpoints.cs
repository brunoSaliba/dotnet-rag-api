using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using RagApi.Api.Auth;
using RagApi.Application.Ingestion;
using RagApi.Application.Query;

namespace RagApi.Api.Endpoints;

internal static partial class AskEndpoints
{
    public const string AskConcurrencyPolicy = "ask";
    public const string AskTimeoutPolicy = "ask-timeout";

    /// <summary>
    /// Teto do corpo, antes do binding (I6): 4000 caracteres (máximo de <c>MaxQuestionChars</c>) escapados como
    /// <c>\uXXXX</c> dão 24 KB, mais folga para o envelope JSON. Acima disso, 413 sem ler nem desserializar.
    /// </summary>
    public const long MaxBodyBytes = 32 * 1024;

    public static IEndpointRouteBuilder MapAskEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/ask", AskAsync)
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .Accepts<AskRequest>("application/json")
            .Produces<AskResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout)
            .RequireAuthorization(AuthExtensions.ReadPolicy)
            .RequireRateLimiting(AskConcurrencyPolicy)
            .WithRequestTimeout(AskTimeoutPolicy);

        return app;
    }

    private static async Task<IResult> AskAsync(
        HttpRequest httpRequest,
        AskService ask,
        IOptions<RetrievalOptions> options,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        // Corpo lido à mão: o tamanho é checado antes de ler (Content-Length) e durante a leitura (o Kestrel corta
        // corpos chunked acima do RequestSizeLimit com BadHttpRequestException 413).
        if (httpRequest.ContentLength > MaxBodyBytes)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, "O corpo da requisição é grande demais.");
        }

        AskRequest? request;
        try
        {
            request = await httpRequest.ReadFromJsonAsync<AskRequest>(cancellationToken);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, "O corpo da requisição é grande demais.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            // JSON inválido ou Content-Type que não é JSON; a mensagem da exceção (que cita o corpo) não sai.
            return Problem(StatusCodes.Status400BadRequest, "O corpo deve ser um JSON com o campo question.");
        }

        // I6: validação antes de qualquer chamada de IA; o limite conta a pergunta bruta, em unidades UTF-16.
        // Só caracteres de controle também é vazio: o sanitize os remove e o provedor receberia texto vazio.
        if (request is null || string.IsNullOrWhiteSpace(request.Question) || string.IsNullOrWhiteSpace(TextSanitizer.SanitizeText(request.Question)))
        {
            return Problem(StatusCodes.Status400BadRequest, "A pergunta é obrigatória.");
        }

        if (request.Question.Length > options.Value.MaxQuestionChars)
        {
            return Problem(StatusCodes.Status400BadRequest, $"A pergunta excede o limite de {options.Value.MaxQuestionChars} caracteres.");
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var outcome = await ask.AskAsync(request.Question, cancellationToken);
        LogQuery(
            loggerFactory.CreateLogger("RagApi.Ask"),
            outcome.Retrieved,
            outcome.Relevant,
            outcome.MaxScore,
            outcome.ChatCalled,
            outcome.Result.Answered,
            (long)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);

        var result = outcome.Result;
        return TypedResults.Ok(new AskResponse(
            result.Answered,
            result.Answer,
            result.Sources.Select(s => new AskSourceResponse(s.DocumentId, s.FileName, s.PageNumber, s.Excerpt, s.Score)).ToList()));
    }

    private static IResult Problem(int status, string title) =>
        TypedResults.Problem(title: title, statusCode: status);

    // Só números (I7): nada da pergunta, dos trechos ou da resposta.
    [LoggerMessage(Level = LogLevel.Information, Message = "Consulta: {Retrieved} trechos recuperados, {Relevant} acima do limiar, score máximo {MaxScore:F3}, chat chamado: {ChatCalled}, respondida: {Answered}, {ElapsedMs} ms.")]
    private static partial void LogQuery(ILogger logger, int retrieved, int relevant, double maxScore, bool chatCalled, bool answered, long elapsedMs);
}

public sealed record AskRequest(string? Question);

public sealed record AskSourceResponse(Guid DocumentId, string FileName, int PageNumber, string Excerpt, double Score);

public sealed record AskResponse(bool Answered, string Answer, IReadOnlyList<AskSourceResponse> Sources);
