using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagApi.Application.Ingestion;

namespace RagApi.Infrastructure.Pdf.Worker;

/// <summary>
/// Extração de texto em processo isolado (I13): um processo filho por upload, com tempo de parede, heap e saída
/// limitados, ambiente vazio e stderr descartado. Travar, quebrar ou estourar o filho vira
/// <see cref="PdfRejectionReason.ProcessingLimit"/>; a API continua respondendo.
/// </summary>
internal sealed partial class ProcessPdfTextExtractor(
    PdfWorkerCommand command,
    IOptions<UploadOptions> options,
    ILogger<ProcessPdfTextExtractor> logger) : IPdfTextExtractor
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReapTimeout = TimeSpan.FromSeconds(5);

    public async Task<ExtractedPdf> ExtractAsync(
        ReadOnlyMemory<byte> pdf, PdfExtractionLimits limits, CancellationToken cancellationToken)
    {
        var upload = options.Value;
        var startInfo = BuildStartInfo(
            command,
            PdfWorkerProtocol.BuildArguments(limits, upload.MaxFileSizeBytes, upload.ParseTimeoutSeconds),
            upload.WorkerHeapLimitMb);

        var run = await RunAsync(
            startInfo, pdf, PdfWorkerProtocol.MaxOutputBytes(limits), TimeSpan.FromSeconds(upload.ParseTimeoutSeconds), cancellationToken);

        if (run.Failure is { } failure)
        {
            LogWorkerFailed(logger, failure, run.ExitCode, run.ElapsedMs);
            throw new PdfRejectedException(PdfRejectionReason.ProcessingLimit);
        }

        try
        {
            return PdfWorkerProtocol.Interpret(run.ExitCode ?? -1, run.Output, limits);
        }
        catch (PdfRejectedException ex) when (ex.Reason == PdfRejectionReason.ProcessingLimit)
        {
            LogWorkerFailed(logger, WorkerFailure.InvalidOutput, run.ExitCode, run.ElapsedMs);
            throw;
        }
    }

    /// <summary>
    /// Sobe o worker em modo probe e falha se ele não responder: muxer, runtimeconfig, deps ou ICU quebrados são
    /// erro de deploy, detectado no startup, e não 400 para o cliente na primeira requisição.
    /// </summary>
    public async Task EnsureWorkerAvailableAsync(CancellationToken cancellationToken)
    {
        EnsureMemoryBudget(options.Value, ReadContainerMemoryLimit(), GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

        var startInfo = BuildStartInfo(command, [PdfWorkerProtocol.ProbeFlag], options.Value.WorkerHeapLimitMb);
        var run = await RunAsync(startInfo, ReadOnlyMemory<byte>.Empty, maxOutputBytes: 1024, ProbeTimeout, cancellationToken);
        if (run.Failure is not null || run.ExitCode != PdfWorkerProtocol.ExitOk)
        {
            throw new InvalidOperationException(
                $"O worker de PDF não respondeu ao probe (falha {run.Failure?.ToString() ?? "nenhuma"}, exit code {run.ExitCode}).");
        }
    }

    private const long Mb = 1024 * 1024;

    /// <summary>Folga por worker além do heap do GC: runtime, JIT, stacks e memória nativa.</summary>
    internal const long WorkerOverheadBytes = 64 * Mb;

    /// <summary>Folga da API além do heap: runtime, JIT, Kestrel, Npgsql, mais o tmpfs de /tmp (64 MB).</summary>
    internal const long ApiOverheadBytes = 192 * Mb;

    /// <summary>
    /// Num container com limite de memória, a API não sobe se o heap dela mais os workers simultâneos não couberem
    /// no limite: senão um OOM do cgroup poderia matar a API em vez do worker. Sem limite (dev), não há o que checar.
    /// </summary>
    internal static void EnsureMemoryBudget(UploadOptions upload, long? containerLimitBytes, long apiHeapLimitBytes)
    {
        if (containerLimitBytes is not { } limit)
        {
            return;
        }

        var required = apiHeapLimitBytes + ApiOverheadBytes
            + (upload.MaxConcurrentUploads * ((upload.WorkerHeapLimitMb * Mb) + WorkerOverheadBytes));
        if (required > limit)
        {
            throw new InvalidOperationException(
                $"Memória insuficiente para os workers de PDF: precisa de {required / Mb} MB e o container tem {limit / Mb} MB. " +
                "Defina DOTNET_GCHeapHardLimit na API ou reduza Rag:Upload:MaxConcurrentUploads/WorkerHeapLimitMb.");
        }
    }

    private static long? ReadContainerMemoryLimit()
    {
        const string CgroupV2Limit = "/sys/fs/cgroup/memory.max";
        if (!OperatingSystem.IsLinux() || !File.Exists(CgroupV2Limit))
        {
            return null;
        }

        return long.TryParse(File.ReadAllText(CgroupV2Limit).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
            ? limit
            : null; // "max": sem limite.
    }

    internal static ProcessStartInfo BuildStartInfo(PdfWorkerCommand command, IEnumerable<string> workerArguments, int heapLimitMb)
    {
        var startInfo = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };

        foreach (var argument in command.Arguments.Concat(workerArguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Nada do ambiente da API (connection string, segredos) chega ao filho: só a allowlist.
        startInfo.Environment.Clear();
        foreach (var (name, value) in WorkerEnvironment(heapLimitMb))
        {
            startInfo.Environment[name] = value;
        }

        return startInfo;
    }

    internal static IReadOnlyDictionary<string, string> WorkerEnvironment(int heapLimitMb)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // O runtime lê este valor em hexadecimal: "201326592" viraria ~8 GB, sem erro.
            ["DOTNET_GCHeapHardLimit"] = "0x" + (heapLimitMb * 1024L * 1024L).ToString("X", CultureInfo.InvariantCulture),
            // Workstation GC: um thread de GC, não um por core (o runtimeconfig da API pede Server GC).
            ["DOTNET_gcServer"] = "0",
            ["DOTNET_EnableDiagnostics"] = "0",
        };

        if (OperatingSystem.IsWindows())
        {
            // Só em dev: o loader do Windows precisa destas duas.
            foreach (var name in new[] { "SystemRoot", "windir" })
            {
                if (Environment.GetEnvironmentVariable(name) is { } value)
                {
                    environment[name] = value;
                }
            }
        }

        return environment;
    }

    internal async Task<WorkerRun> RunAsync(
        ProcessStartInfo startInfo, ReadOnlyMemory<byte> input, long maxOutputBytes, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // O prazo conta desde antes do start e cobre também a escrita no stdin.
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        using var process = new Process { StartInfo = startInfo };
        var stopwatch = Stopwatch.StartNew();

        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            // fork/exec falhou (EAGAIN, ENOMEM, pids_limit): sob carga é exatamente o que um atacante provoca.
            return WorkerRun.Failed(WorkerFailure.Start, stopwatch);
        }

        // O filho está vivo e bloqueado lendo o stdin: hora de rebaixá-lo antes do parse.
        Deprioritize(process);

        // stdin, stdout e stderr em paralelo: um pipe cheio e não lido travaria pai e filho.
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, linked.Token);
        var stdout = ReadCappedAsync(process.StandardOutput.BaseStream, maxOutputBytes, linked.Token);
        var stdin = WriteInputAsync(process.StandardInput.BaseStream, input, linked.Token);

        try
        {
            var output = await stdout;
            if (output is null)
            {
                return WorkerRun.Failed(WorkerFailure.OutputTooLarge, stopwatch);
            }

            await stdin;
            await stderr;
            await process.WaitForExitAsync(linked.Token);
            return new WorkerRun(null, process.ExitCode, output, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return WorkerRun.Failed(WorkerFailure.Timeout, stopwatch);
        }
        catch (IOException)
        {
            return WorkerRun.Failed(WorkerFailure.Pipe, stopwatch);
        }
        finally
        {
            // Cancelamento da requisição, timeout ou saída grande: mata a árvore e colhe o processo antes de soltar o
            // slot do limiter, para a memória do filho já ter voltado quando o próximo upload subir.
            await linked.CancelAsync();
            await KillAndReapAsync(process, stdin, stdout, stderr);
        }
    }

    /// <summary>
    /// O filho perde do processo da API na disputa por CPU e de memória no OOM killer do cgroup. Feito pelo pai,
    /// e não só pelo filho, para a falha ser visível no log.
    /// </summary>
    private void Deprioritize(Process process)
    {
        try
        {
            // Unix: nice 10 no thread principal do filho, onde roda o parse. Subir o nice não exige privilégio.
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            if (OperatingSystem.IsLinux())
            {
                File.WriteAllText($"/proc/{process.Id}/oom_score_adj", "1000");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            LogDeprioritizeFailed(logger, ex.GetType().Name);
        }
    }

    private static async Task KillAndReapAsync(Process process, params Task[] pipes)
    {
#pragma warning disable CA1031 // Limpeza: o resultado já foi decidido; nenhuma exceção daqui pode trocá-lo nem pular o reap.
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Já saiu entre a checagem e o Kill, ou parte da árvore não pôde ser morta (AggregateException).
        }

        using var reap = new CancellationTokenSource(ReapTimeout);
        try
        {
            await process.WaitForExitAsync(reap.Token);
        }
        catch (OperationCanceledException)
        {
            // Não colhido no prazo (estado D): o processo já recebeu o sinal; não segura a requisição para sempre.
        }

        foreach (var pipe in pipes)
        {
            try
            {
                await pipe;
            }
            catch (Exception)
            {
                // Pipes de um filho morto ou cancelado.
            }
        }
#pragma warning restore CA1031
    }

    private static async Task WriteInputAsync(Stream stdin, ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        try
        {
            await stdin.WriteAsync(input, cancellationToken);
            await stdin.FlushAsync(cancellationToken);
        }
        catch (IOException)
        {
            // EPIPE: o filho saiu antes de ler tudo; o exit code decide o resultado.
        }
        finally
        {
            try
            {
                await stdin.DisposeAsync();
            }
            catch (IOException)
            {
                // Idem: fechar o pipe de um filho morto.
            }
        }
    }

    /// <summary>Lê até o fim, ou devolve <c>null</c> assim que passar do teto.</summary>
    private static async Task<byte[]?> ReadCappedAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    // Só exit code, motivo e tempo: nada do stderr nem do conteúdo (I7).
    [LoggerMessage(Level = LogLevel.Warning, Message = "PDF worker failed: {Failure}, exit code {ExitCode}, {ElapsedMs} ms")]
    private static partial void LogWorkerFailed(ILogger logger, WorkerFailure failure, int? exitCode, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PDF worker priority or oom_score_adj not applied: {ErrorType}")]
    private static partial void LogDeprioritizeFailed(ILogger logger, string errorType);
}

internal enum WorkerFailure
{
    Start,
    Timeout,
    OutputTooLarge,
    Pipe,
    InvalidOutput,
}

internal sealed record WorkerRun(WorkerFailure? Failure, int? ExitCode, byte[] Output, long ElapsedMs)
{
    public static WorkerRun Failed(WorkerFailure failure, Stopwatch stopwatch) =>
        new(failure, null, [], stopwatch.ElapsedMilliseconds);
}
