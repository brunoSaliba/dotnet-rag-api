using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using RagApi.Application.Abstractions;
using RagApi.Application.Ingestion;
using RagApi.Infrastructure.Pdf.Worker;
using RagApi.Infrastructure.Persistence;

namespace RagApi.Infrastructure;

public static class DependencyInjection
{
    private const string PostgresHealthCheck = "postgres";

    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = BuildConnectionString(configuration);

        // Sem EnableSensitiveDataLogging e sem log de parâmetros (invariante I7).
        services.AddDbContext<RagDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql => npgsql.UseVector()));

        services.AddScoped<IDocumentRepository, DocumentRepository>();

        services.AddHealthChecks()
            .AddDbContextCheck<RagDbContext>(PostgresHealthCheck, tags: ["ready"]);

        // Timeout curto: o /health/ready não pode ficar pendurado se o banco travar.
        services.Configure<HealthCheckServiceOptions>(options =>
        {
            foreach (var registration in options.Registrations.Where(r => r.Name == PostgresHealthCheck))
            {
                registration.Timeout = TimeSpan.FromSeconds(3);
            }
        });

        return services;
    }

    /// <summary>
    /// Extrator de PDF em processo isolado (I13): a API registra o lançador; o PdfPig roda só no worker.
    /// </summary>
    /// <param name="appDllPath">A dll da aplicação, que o worker executa com <c>--pdf-worker</c> (D10 da FEAT-003).</param>
    public static IServiceCollection AddPdfTextExtraction(this IServiceCollection services, string appDllPath)
    {
        services.AddSingleton(sp => PdfWorkerCommand.ForApp(
            appDllPath, sp.GetRequiredService<IOptions<UploadOptions>>().Value.WorkerDotnetPath));
        services.AddSingleton<ProcessPdfTextExtractor>();
        services.AddSingleton<IPdfTextExtractor>(sp => sp.GetRequiredService<ProcessPdfTextExtractor>());
        return services;
    }

    /// <summary>Probe do worker de PDF no startup; a API não sobe se o worker não responder.</summary>
    public static Task EnsurePdfWorkerAvailableAsync(this IServiceProvider services, CancellationToken cancellationToken = default) =>
        services.GetRequiredService<ProcessPdfTextExtractor>().EnsureWorkerAvailableAsync(cancellationToken);

    /// <summary>
    /// Aplica migrations pendentes quando <c>Database:ApplyMigrationsOnStartup</c> é true (só no ambiente local/compose).
    /// </summary>
    public static async Task ApplyMigrationsIfEnabledAsync(this IServiceProvider services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
        {
            return;
        }

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RagDbContext>().Database.MigrateAsync();
    }

    /// <summary>
    /// Monta a connection string a partir de <c>ConnectionStrings:Postgres</c> (sem senha) e <c>Database:Password</c>
    /// (Compose secret, user-secrets ou variável). O builder escapa os valores: a senha não injeta parâmetros.
    /// </summary>
    internal static string BuildConnectionString(IConfiguration configuration)
    {
        var raw = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException("ConnectionStrings:Postgres não está configurada.");
        }

        var builder = new NpgsqlConnectionStringBuilder(raw);

        var password = configuration["Database:Password"];
        if (!string.IsNullOrEmpty(password))
        {
            // Mesma limpeza do deploy/db/init.sql (só CR/LF), para as duas pontas verem a mesma senha.
            builder.Password = password.TrimEnd('\r', '\n');
        }

        // O Detail de PostgresException pode conter dados da linha; não pode chegar a logs (invariante I7).
        if (builder.IncludeErrorDetail)
        {
            throw new InvalidOperationException("'Include Error Detail' não é permitido na connection string.");
        }

        return builder.ConnectionString;
    }
}
