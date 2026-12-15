using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using RagApi.Api;
using RagApi.Api.Auth;
using RagApi.Api.Endpoints;
using RagApi.Infrastructure;
using RagApi.Infrastructure.Ai;
using RagApi.Infrastructure.Pdf.Worker;

// D10 da FEAT-003: o mesmo binário, chamado com --pdf-worker, é o processo isolado de parse de PDF.
// Sai antes de montar o host: sem configuração, DI nem segredos no filho.
if (PdfWorker.IsWorkerInvocation(args))
{
    return PdfWorker.Run(args[1..]);
}

var builder = WebApplication.CreateBuilder(args);

// Compose secrets: cada arquivo em /run/secrets vira uma chave (Database__Password -> Database:Password).
builder.Configuration.AddKeyPerFile("/run/secrets", optional: true);

// Erros padronizados (RFC 9457). Exceções não tratadas viram 500 em ProblemDetails,
// sem stack trace fora de Development.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<AiProviderExceptionHandler>();

// Corpo inválido (JSON quebrado) é 400 em qualquer ambiente; em Development o padrão seria lançar e virar 500.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

// "live" não depende de nada externo; "ready" inclui os checks com a tag "ready" (Postgres).
builder.Services.AddHealthChecks();
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddAiProvider(builder.Configuration);
builder.Services.AddDocumentUpload(builder.Configuration);
builder.Services.AddQuestionAnswering(builder.Configuration);
builder.Services.AddTrustedForwardedHeaders(builder.Configuration);
builder.Services.AddApiRateLimiting(builder.Configuration);
builder.Services.AddApiKeyAuthentication(builder.Configuration);

builder.Services.AddOpenApi();

var app = builder.Build();

// I29: valida as chaves antes de qualquer efeito (migrations); o ValidateOnStart só rodaria no start do host.
_ = app.Services.GetRequiredService<IOptions<ApiKeyOptions>>().Value;

await app.Services.ApplyMigrationsIfEnabledAsync(app.Configuration);
await app.Services.EnsurePdfWorkerAvailableAsync();

app.UseTrustedForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseApiKeyAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseRequestTimeouts();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

// Health checks são os únicos endpoints sem chave (I26), para o orquestrador.
// Só o live fica fora do rate limit: não toca em nada externo. O ready consulta o Postgres a cada chamada; isento,
// um flood esgotaria o pool de conexões, então ele fica no limite geral.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).DisableRateLimiting().AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();
app.MapDocumentsEndpoints();
app.MapAskEndpoints();

await app.RunAsync();
return 0;

// Expõe a classe Program para o WebApplicationFactory dos testes de integração.
public partial class Program;
