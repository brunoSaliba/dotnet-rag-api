using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RagApi.Infrastructure.Pdf;
using RagApi.Infrastructure.Pdf.Worker;
using RagApi.IntegrationTests.Infrastructure;
using UglyToad.PdfPig;

namespace RagApi.IntegrationTests.Documents;

/// <summary>
/// I13: o parse roda em outro processo. Um worker que trava, quebra, estoura ou mente vira 400, o processo é
/// morto e colhido, e a API continua respondendo. Os modos de falha vêm do RagApi.FakePdfWorker (determinístico).
/// </summary>
[Collection("api")]
public sealed class PdfWorkerIsolationTests(PostgresApiFixture fixture)
{
    private const string ProcessingLimitTitle = "O PDF excede os limites de processamento.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("crash")]
    [InlineData("hang")]
    [InlineData("flood-stdout")]
    [InlineData("garbage")]
    [InlineData("forged-reason")]
    [InlineData("alloc")]
    public async Task Failing_worker_becomes_400_and_is_killed_while_api_keeps_serving(string mode)
    {
        using var worker = new FakeWorker(mode);
        await using var factory = worker.CreateFactory(fixture.Factory, parseTimeoutSeconds: 3, heapLimitMb: 64);
        using var client = factory.CreateApiClient();
        var stopwatch = Stopwatch.StartNew();

        using var response = await client.PostAsync("/documents", Form(TestPdfs.Unique()), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProcessingLimitTitle, await ReadTitleAsync(response));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Demorou {stopwatch.Elapsed}.");
        Assert.False(IsRunning(worker.ReadPid()), "O worker continua vivo depois da resposta.");

        using var live = await client.GetAsync("/health/live", Ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Megabytes_of_stderr_without_newline_are_drained_and_discarded()
    {
        using var worker = new FakeWorker("flood-stderr");
        var logs = new CapturingLoggerProvider();
        await using var factory = worker.CreateFactory(fixture.Factory, parseTimeoutSeconds: 10, heapLimitMb: 64, logs);
        using var client = factory.CreateApiClient();

        using var response = await client.PostAsync("/documents", Form(TestPdfs.Unique()), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain(logs.Lines, line => line.Contains("eeeeeeee", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancelled_request_kills_the_worker()
    {
        using var worker = new FakeWorker("hang");
        await using var factory = worker.CreateFactory(fixture.Factory, parseTimeoutSeconds: 120, heapLimitMb: 64);
        using var client = factory.CreateApiClient();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var request = client.PostAsync("/documents", Form(TestPdfs.Unique()), cancel.Token);
        var pid = await worker.WaitForPidAsync(Ct);
        Assert.True(IsRunning(pid), "O worker de upload não estava rodando antes do cancelamento.");
        if (OperatingSystem.IsLinux())
        {
            // O pai oferece o filho ao OOM killer do cgroup antes da API.
            Assert.True(await WaitUntilAsync(
                () => File.ReadAllText($"/proc/{pid}/oom_score_adj").Trim() == "1000", TimeSpan.FromSeconds(5)));
        }

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        Assert.True(await WaitUntilAsync(() => !IsRunning(pid), TimeSpan.FromSeconds(15)), "O worker sobreviveu ao cancelamento.");
    }

    [Fact]
    public async Task Real_worker_stack_overflow_is_contained_in_the_child()
    {
        // Pré-condição: a cadeia passa pela varredura estrutural. Se o PdfPig ou o guard mudarem, o teste avisa
        // em vez de passar pelo motivo errado.
        var pdf = TestPdfs.FormChainWithComments(depth: 20_000);
        using (var document = PdfDocument.Open(pdf, new ParsingOptions { UseLenientParsing = false }))
        {
            PdfStructureGuard.EnsureWithinBudget(document, PdfPigTextExtractor.DefaultMaxDecodedBytes);
        }

        var logs = new CapturingLoggerProvider();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        using var client = factory.CreateApiClient();

        using var response = await client.PostAsync("/documents", Form(pdf), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ProcessingLimitTitle, await ReadTitleAsync(response));
        // InvalidOutput (pilha estourada) ou Timeout num runner lento: os dois provam a contenção no filho.
        Assert.Contains(logs.Lines, line => line.Contains("PDF worker failed:", StringComparison.Ordinal));

        using var live = await client.GetAsync("/health/live", Ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    private static MultipartFormDataContent Form(byte[] pdf)
    {
        var part = new ByteArrayContent(pdf);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return new MultipartFormDataContent { { part, "file", "arquivo.pdf" } };
    }

    private static async Task<string?> ReadTitleAsync(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        return json.RootElement.GetProperty("title").GetString();
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100, Ct);
        }

        return condition();
    }

    /// <summary>Aponta o comando do worker para o RagApi.FakePdfWorker num modo, com um arquivo de PID próprio.</summary>
    private sealed class FakeWorker(string mode) : IDisposable
    {
        private readonly string _pidFile = Path.Combine(Path.GetTempPath(), $"ragapi-fake-worker-{Guid.NewGuid():N}.pid");

        public WebApplicationFactory<Program> CreateFactory(
            WebApplicationFactory<Program> baseFactory, int parseTimeoutSeconds, int heapLimitMb, CapturingLoggerProvider? logs = null)
        {
            var dotnet = PdfWorkerCommand.ForApp(typeof(Program).Assembly.Location, dotnetPathOverride: null).FileName;
            var command = new PdfWorkerCommand(
                dotnet, ["exec", Path.Combine(AppContext.BaseDirectory, "RagApi.FakePdfWorker.dll"), mode, _pidFile]);

            return baseFactory.WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Rag:Upload:ParseTimeoutSeconds", parseTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
                builder.UseSetting("Rag:Upload:WorkerHeapLimitMb", heapLimitMb.ToString(CultureInfo.InvariantCulture));
                builder.ConfigureTestServices(services => services.AddSingleton(command));
                if (logs is not null)
                {
                    builder.ConfigureLogging(logging => logging.AddProvider(logs));
                }
            });
        }

        public int ReadPid() => int.Parse(File.ReadAllText(_pidFile), CultureInfo.InvariantCulture);

        public async Task<int> WaitForPidAsync(CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(_pidFile) && int.TryParse(File.ReadAllText(_pidFile), CultureInfo.InvariantCulture, out var pid))
                {
                    return pid;
                }

                await Task.Delay(50, cancellationToken);
            }

            throw new TimeoutException("O worker falso não escreveu o PID.");
        }

        public void Dispose() => File.Delete(_pidFile);
    }
}
