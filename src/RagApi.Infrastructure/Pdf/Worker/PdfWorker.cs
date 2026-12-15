using System.Text.Json;
using RagApi.Application.Ingestion;
using UglyToad.PdfPig;

namespace RagApi.Infrastructure.Pdf.Worker;

/// <summary>
/// Lado filho do parse isolado (I13). Roda no mesmo binário da API, chamado com <c>--pdf-worker</c> antes de o
/// host web ser montado: sem DI, sem configuração e sem segredos. Rejeições conhecidas saem com exit code 3 e
/// motivo; qualquer outra falha (OOM, StackOverflow, exceção não tratada) derruba só este processo.
/// </summary>
public static class PdfWorker
{
    public static bool IsWorkerInvocation(string[] args) =>
        args.Length > 0 && args[0] == PdfWorkerProtocol.WorkerFlag;

    /// <param name="args">Os argumentos depois de <c>--pdf-worker</c>.</param>
    public static int Run(string[] args)
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        return Run(args, stdin, stdout, request =>
        {
            // Só no processo filho de verdade: em testes, o mesmo código roda dentro do host de testes.
            StartWatchdog(TimeSpan.FromSeconds(request.TimeoutSeconds + 5));
            PreferOomKill();
        });
    }

    internal static int Run(IReadOnlyList<string> args, Stream stdin, Stream stdout, Action<WorkerRequest>? onStart = null)
    {
        if (args is [PdfWorkerProtocol.ProbeFlag])
        {
            // Probe do startup: prova que runtime, deps e PdfPig carregam neste ambiente (ICU, runtimeconfig).
            GC.KeepAlive(typeof(PdfDocument));
            return PdfWorkerProtocol.ExitOk;
        }

        if (!PdfWorkerProtocol.TryParseArguments(args, out var request))
        {
            return PdfWorkerProtocol.ExitUsage;
        }

        onStart?.Invoke(request);

        // O filho não confia no pai: lê no máximo o tamanho máximo do arquivo + 1 byte.
        var pdf = ReadCapped(stdin, request.MaxFileBytes);
        if (pdf is null)
        {
            return PdfWorkerProtocol.ExitUsage;
        }

        WorkerOutput output;
        int exitCode;
        try
        {
            var extracted = new PdfPigTextExtractor().Extract(pdf, request.Limits);
            if (extracted.Pages.Count == 0)
            {
                throw new PdfRejectedException(PdfRejectionReason.Malformed);
            }

            output = new WorkerOutput(
                PdfWorkerProtocol.KindPages,
                [.. extracted.Pages.Select(page => new WorkerPage(page.PageNumber, page.Text))],
                Reason: null);
            exitCode = PdfWorkerProtocol.ExitOk;
        }
        catch (PdfRejectedException ex)
        {
            output = new WorkerOutput(PdfWorkerProtocol.KindRejected, Pages: null, ex.Reason.ToString());
            exitCode = PdfWorkerProtocol.ExitRejected;
        }

        JsonSerializer.Serialize(stdout, output, PdfWorkerProtocol.JsonOptions);
        stdout.Flush();
        return exitCode;
    }

    private static byte[]? ReadCapped(Stream input, long maxBytes)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = input.Read(chunk)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Se o pai morrer sem matar o filho (dev, fora do container), o filho se encerra sozinho.</summary>
    private static void StartWatchdog(TimeSpan deadline)
    {
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(deadline);
            Environment.FailFast("PDF worker watchdog expired.");
        })
        {
            IsBackground = true,
            Name = "pdf-worker-watchdog",
        };
        watchdog.Start();
    }

    /// <summary>Num OOM do cgroup, o kernel mata este processo e não a API (aumentar o score não exige privilégio).</summary>
    private static void PreferOomKill()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            File.WriteAllText("/proc/self/oom_score_adj", "1000");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço: sem /proc gravável, o limite de heap do filho ainda vale.
        }
    }
}
