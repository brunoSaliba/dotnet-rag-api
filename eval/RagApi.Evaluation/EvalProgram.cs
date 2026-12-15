using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagApi.Api.Auth;
using RagApi.Application.Ai;
using RagApi.Application.Query;
using RagApi.Evaluation.Core;
using RagApi.Evaluation.Core.Metrics;
using RagApi.Evaluation.Core.Report;
using Testcontainers.PostgreSql;

namespace RagApi.Evaluation;

/// <summary>
/// Avaliação offline do RAG (FEAT-010): sobe Postgres (Testcontainers) e a API inteira em processo, ingere o dataset
/// fictício e faz cada pergunta em dois passes — retrieval puro (<see cref="AskService.RetrieveAsync"/>) e
/// <c>POST /ask</c> — contra o provedor real. Uso: <c>dotnet run --project eval/RagApi.Evaluation [-- --no-judge]</c>, ou <c>-- --export-pdfs &lt;pasta&gt;</c> para só gravar os PDFs.
/// </summary>
internal static class EvalProgram
{
    // Mesmo digest do docker-compose.yml e dos testes de integração.
    private const string PostgresImage =
        "pgvector/pgvector:0.8.4-pg18@sha256:212765b63c1462883de295c4c415edcd22191b8d8d46853e86ad05d4b577a4cb";

    /// <summary>Única configuração local repassada à API.</summary>
    private static readonly string[] ForwardedSettings =
        ["Ai:Provider", "Ai:Endpoint", "Ai:ApiKey", "Ai:EmbeddingModel", "Ai:ChatModel", "Rag:Retrieval:MinSimilarity"];

    private static readonly string[] RateLimitSettings =
        ["Rag:RateLimit:RequestsPerMinute", "Rag:RateLimit:AskPerMinute", "Rag:RateLimit:UploadsPerMinute"];

    private static int ExportPdfs(string? directory, string? configuredFont)
    {
        if (string.IsNullOrWhiteSpace(directory) || directory.StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Uso: dotnet run --project eval/RagApi.Evaluation -- --export-pdfs <pasta>");
            return 2;
        }

        var fontPath = DatasetPdfBuilder.FindFont(configuredFont is { Length: > 0 } ? Path.GetFullPath(configuredFont) : null);
        if (fontPath is null)
        {
            Console.Error.WriteLine("Nenhuma fonte TrueType com acentos encontrada. Defina Eval:FontPath (ex.: DejaVuSans.ttf).");
            return 6;
        }

        var target = Path.GetFullPath(directory);
        Directory.CreateDirectory(target);
        foreach (var document in EvalDataset.LoadEmbedded().Documents)
        {
            // O nome vem do dataset embutido; GetFileName impede que ele aponte para fora da pasta.
            var fileName = Path.GetFileName(document.FileName);
            File.WriteAllBytes(Path.Combine(target, fileName), DatasetPdfBuilder.Build(document.Pages, fontPath));
            Console.WriteLine($"{fileName}: {document.Pages.Count} páginas");
        }

        return 0;
    }

    public static async Task<int> Main(string[] args)
    {
        var useJudge = !args.Contains("--no-judge", StringComparer.Ordinal);
        var local = new ConfigurationBuilder()
            .AddUserSecrets(typeof(EvalProgram).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

        // FEAT-013 (D44): só exporta os PDFs do dataset, para a carga de demonstração; não precisa de chave nem de Docker.
        var exportIndex = Array.IndexOf(args, "--export-pdfs");
        if (exportIndex >= 0)
        {
            return ExportPdfs(args.ElementAtOrDefault(exportIndex + 1), local["Eval:FontPath"]);
        }

        // I22: falha fechado sem chave, e a chave nunca é impressa.
        var apiKey = local["Ai:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Console.Error.WriteLine("Sem chave. Rode: dotnet user-secrets set Ai:ApiKey <chave> --project eval/RagApi.Evaluation");
            return 2;
        }

        // Chave real não tem espaço; com espaço, quase sempre foi colado o comando inteiro no lugar da chave.
        if (apiKey.Any(char.IsWhiteSpace))
        {
            Console.Error.WriteLine("A chave gravada contém espaços: provavelmente o comando foi colado no lugar dela. Grave só a chave.");
            return 2;
        }

        // Relativo ao diretório de onde o usuário rodou, resolvido antes da troca de diretório abaixo.
        var configuredFont = local["Eval:FontPath"] is { Length: > 0 } font ? Path.GetFullPath(font) : null;
        var maxCost = decimal.Parse(local["Eval:MaxEstimatedCostUsd"] ?? "0.50", CultureInfo.InvariantCulture);
        var dataset = EvalDataset.LoadEmbedded();
        var startedAt = DateTimeOffset.UtcNow;

        // O WebApplicationFactory lê o MvcTestingAppManifest.json relativo ao diretório atual: a raiz é resolvida antes.
        var repositoryRoot = FindRepositoryRoot();
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        try
        {
            return await RunAsync(local, apiKey, useJudge, configuredFont, maxCost, dataset, startedAt, repositoryRoot);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Execução cancelada (Ctrl+C ou limite de 30 minutos). Nenhum relatório gerado.");
            return 130;
        }
    }

    private static async Task<int> RunAsync(
        IConfiguration local,
        string apiKey,
        bool useJudge,
        string? configuredFont,
        decimal maxCost,
        EvalDataset dataset,
        DateTimeOffset startedAt,
        string repositoryRoot)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        var ct = cts.Token;

        Console.WriteLine("Subindo Postgres (Testcontainers)...");
        await using var postgres = new PostgreSqlBuilder(PostgresImage).Build();
        await postgres.StartAsync(ct);

        var usage = new UsageCapture();

        // Chave de API efêmera, só desta execução: substitui a lista inteira (o host roda em Development e carregaria as
        // chaves do user-secrets da API). Nunca é impressa nem gravada.
        var accessKey = "rag_" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", postgres.GetConnectionString());
            builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
            foreach (var key in ForwardedSettings)
            {
                if (local[key] is { Length: > 0 } value)
                {
                    builder.UseSetting(key, value);
                }
            }

            // Um único cliente (TestServer) faz todas as requisições: limites por IP fora do caminho.
            foreach (var key in RateLimitSettings)
            {
                builder.UseSetting(key, "10000");
            }

            builder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(usage);
            });

            builder.ConfigureTestServices(services => services.PostConfigure<ApiKeyOptions>(options => options.ApiKeys =
            [
                new ApiKeyEntry { Id = "evaluation", Hash = ApiKeyVerifier.HashOf(accessKey), Scopes = [ApiKeyScopes.Read, ApiKeyScopes.Write] },
            ]));
        });

        // Startup (migrations, probe do worker) sem chamada paga; daqui saem os parâmetros reais da API.
        var services = factory.Services;
        var settings = services.GetRequiredService<AskSettings>();
        var pricing = services.GetRequiredService<IOptions<AiPricingOptions>>().Value;
        var ai = services.GetRequiredService<IOptions<AiOptions>>().Value;

        // I24: teto de custo antes da primeira chamada paga.
        var estimate = CostEstimator.Estimate(
            dataset,
            settings.TopK,
            settings.MaxOutputTokens,
            useJudge,
            new Prices(pricing.EmbeddingPerMillionTokens, pricing.ChatInputPerMillionTokens, pricing.ChatOutputPerMillionTokens));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Custo estimado (teto): US$ {estimate:0.0000}; limite US$ {maxCost:0.00}."));
        if (estimate > maxCost)
        {
            Console.Error.WriteLine("Estimativa acima do limite (Eval:MaxEstimatedCostUsd). Nada foi enviado ao provedor.");
            return 3;
        }

        // Valores efetivos da API (padrões incluídos); RunInfo só lê as chaves da allowlist (I22).
        var effective = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Ai:Provider"] = ai.Provider,
            ["Ai:EmbeddingModel"] = ai.EmbeddingModel,
            ["Ai:ChatModel"] = ai.ChatModel,
            ["Eval:JudgeModel"] = local["Eval:JudgeModel"],
        };
        var run = RunInfo.From(effective.GetValueOrDefault, startedAt, settings.TopK, settings.MinSimilarity, useJudge);
        if (useJudge && string.Equals(ai.Provider, "AzureOpenAI", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(local["Eval:JudgeModel"]))
        {
            Console.Error.WriteLine("No Azure, defina Eval:JudgeModel com o nome do deployment do juiz (ou use --no-judge).");
            return 7;
        }

        Console.WriteLine($"Provedor {run.Provider}; embedding {run.EmbeddingModel}; chat {run.ChatModel}; juiz {run.JudgeModel ?? "desligado"}.");

        var fontPath = DatasetPdfBuilder.FindFont(configuredFont);
        if (fontPath is null)
        {
            Console.Error.WriteLine("Nenhuma fonte TrueType com acentos encontrada. Defina Eval:FontPath (ex.: DejaVuSans.ttf).");
            return 6;
        }

        using var http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-API-Key", accessKey);
        http.Timeout = TimeSpan.FromMinutes(2);

        foreach (var document in dataset.Documents)
        {
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(DatasetPdfBuilder.Build(document.Pages, fontPath));
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", document.FileName);

            using var response = await http.PostAsync(new Uri("/documents", UriKind.Relative), form, ct);
            var created = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<UploadReply>(ct) : null;
            if (created is null || created.PageCount != document.Pages.Count)
            {
                Console.Error.WriteLine($"Falha ao ingerir {document.FileName}: HTTP {(int)response.StatusCode}.");
                return 4;
            }

            Console.WriteLine($"Ingerido {document.FileName}: {created.PageCount} páginas, {created.ChunkCount} chunks.");
        }

        using var judge = useJudge
            ? Judge.Create(run.Provider, ai.Endpoint, apiKey, run.JudgeModel!)
            : null;
        var judgeFailures = 0;

        var questions = new List<QuestionResult>();
        var observations = new List<AnswerObservation>();
        var judgeScores = new Dictionary<string, List<double>>(StringComparer.Ordinal);

        foreach (var question in dataset.Questions)
        {
            Retrieval retrieval;
            using (var scope = services.CreateScope())
            {
                retrieval = await scope.ServiceProvider.GetRequiredService<AskService>().RetrieveAsync(question.Question, ct);
            }

            var ranked = retrieval.Chunks.Select(c => new RetrievedSource(c.FileName, c.PageNumber, c.Score)).ToList();
            var hitRank = RetrievalMetrics.FirstHitRank(question, ranked);

            using var response = await http.PostAsJsonAsync(new Uri("/ask", UriKind.Relative), new { question = question.Question }, ct);
            var reply = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<AskReply>(ct) : null;
            if (reply is null)
            {
                Console.Error.WriteLine($"{question.Id}: /ask falhou com HTTP {(int)response.StatusCode}.");
                return 5;
            }

            var cited = reply.Sources.Select(s => new ExpectedSource(s.FileName, s.PageNumber)).Distinct().ToList();

            Dictionary<string, double>? scores = null;
            if (judge is not null && question.Answerable && reply.Answered)
            {
                var context = string.Join("\n\n", retrieval.Chunks.Where(c => c.Score >= settings.MinSimilarity).Select(c => c.Content));
                try
                {
                    scores = await Judge.EvaluateAsync(judge, question, reply.Answer, context, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Uma falha do juiz não descarta o run já pago: conta e segue (só o tipo; a mensagem pode trazer o corpo do provedor).
                    Console.Error.WriteLine($"{question.Id}: juiz falhou ({ex.GetType().Name}).");
                    scores = [];
                }

                judgeFailures += Judge.MetricCount - scores.Count;
                foreach (var (metric, value) in scores)
                {
                    (judgeScores.TryGetValue(metric, out var list) ? list : judgeScores[metric] = []).Add(value);
                }
            }

            questions.Add(new QuestionResult(question.Id, question.Answerable, retrieval.MaxScore, hitRank, reply.Answered, cited, scores));
            observations.Add(new AnswerObservation(question, reply.Answered, cited));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{question.Id}: maior score {retrieval.MaxScore:0.00}, acerto na posição {hitRank?.ToString(CultureInfo.InvariantCulture) ?? "-"}, respondeu {reply.Answered}."));
        }

        var sweep = ThresholdSweep.Compute(questions.Select(q => (q.Answerable, q.MaxScore)), ThresholdSweep.DefaultThresholds);
        var (input, output, cost) = usage.Totals;
        var report = new EvalReport(
            run,
            RetrievalMetrics.Compute(dataset.Questions.Zip(questions, (q, r) => (q, r.HitRank))),
            AnswerMetrics.Compute(observations),
            sweep,
            ThresholdSweep.Recommend(sweep, dataset.Questions.Count(q => q.Answerable)),
            judgeScores.ToDictionary(p => p.Key, p => p.Value.Average(), StringComparer.Ordinal),
            judgeFailures,
            new UsageSummary(input, output, cost, estimate),
            questions);

        var directory = Path.Combine(repositoryRoot, "eval", "results", startedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), ReportWriter.ToJson(report), ct);
        await File.WriteAllTextAsync(Path.Combine(directory, "report.md"), ReportWriter.ToMarkdown(report), ct);
        Console.WriteLine($"Relatório: {Path.Combine(directory, "report.md")}");
        return 0;
    }

    /// <summary>A pasta com RagApi.slnx acima do diretório atual; senão, o diretório atual.</summary>
    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RagApi.slnx")))
            {
                return dir.FullName;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private sealed record UploadReply(Guid Id, string FileName, int PageCount, int ChunkCount);

    private sealed record AskReply(bool Answered, string Answer, IReadOnlyList<AskSourceReply> Sources);

    private sealed record AskSourceReply(string FileName, int PageNumber, double Score);
}
