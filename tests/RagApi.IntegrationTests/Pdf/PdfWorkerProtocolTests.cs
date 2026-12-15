using System.Text;
using RagApi.Application.Ingestion;
using RagApi.Infrastructure.Pdf.Worker;
using RagApi.IntegrationTests.Infrastructure;

namespace RagApi.IntegrationTests.Pdf;

/// <summary>
/// I13/I14 sem processo: ambiente do filho, validação da saída e o lado filho do protocolo, em memória.
/// </summary>
public sealed class PdfWorkerProtocolTests
{
    private static readonly PdfExtractionLimits Limits = new(MaxPages: 3, MaxExtractedChars: 20);

    [Fact]
    public void Child_environment_is_only_the_allowlist_with_heap_limit_in_hex()
    {
        const string Sentinel = "RAGAPI_TEST_SECRET_SENTINEL";
        Environment.SetEnvironmentVariable(Sentinel, "segredo");
        try
        {
            var command = new PdfWorkerCommand("dotnet", ["exec", "app.dll", PdfWorkerProtocol.WorkerFlag]);
            var startInfo = ProcessPdfTextExtractor.BuildStartInfo(command, ["--probe"], heapLimitMb: 192);

            string[] allowed = OperatingSystem.IsWindows()
                ? ["DOTNET_GCHeapHardLimit", "DOTNET_gcServer", "DOTNET_EnableDiagnostics", "SystemRoot", "windir"]
                : ["DOTNET_GCHeapHardLimit", "DOTNET_gcServer", "DOTNET_EnableDiagnostics"];
            Assert.Equal(allowed.Order(StringComparer.OrdinalIgnoreCase), startInfo.Environment.Keys.Order(StringComparer.OrdinalIgnoreCase));
            Assert.Equal("0xC000000", startInfo.Environment["DOTNET_GCHeapHardLimit"]);
            Assert.Equal("0", startInfo.Environment["DOTNET_gcServer"]);
            Assert.False(startInfo.UseShellExecute);
            Assert.Equal(["exec", "app.dll", "--pdf-worker", "--probe"], startInfo.ArgumentList);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Sentinel, null);
        }
    }

    [Theory]
    [InlineData(0, "isto não é JSON")]
    [InlineData(0, "")]
    [InlineData(0, """{"kind":"rejected","reason":"Malformed"}""")]
    [InlineData(3, """{"kind":"pages","pages":[{"number":1,"text":"a"}]}""")]
    [InlineData(3, """{"kind":"rejected","reason":"ProcessingLimit"}""")]
    [InlineData(3, """{"kind":"rejected","reason":"NoExtractableText"}""")]
    [InlineData(3, """{"kind":"rejected","reason":"1"}""")]
    [InlineData(1, """{"kind":"pages","pages":[{"number":1,"text":"a"}]}""")]
    [InlineData(0, """{"kind":"pages","pages":[{"number":2,"text":"a"}]}""")]
    [InlineData(0, """{"kind":"pages","pages":[]}""")]
    [InlineData(0, """{"kind":"pages","pages":[{"number":1,"text":null}]}""")]
    [InlineData(0, """{"kind":"pages","pages":[{"number":1,"text":"a"},{"number":2,"text":"b"},{"number":3,"text":"c"},{"number":4,"text":"d"}]}""")]
    [InlineData(0, """{"kind":"pages","pages":[{"number":1,"text":"aaaaaaaaaaaaaaaaaaaaa"}]}""")]
    [InlineData(0, """{"kind":"pages","pages":[{"number":1,"text":"a"}],"reason":"Malformed"}""")]
    public void Untrusted_worker_output_that_does_not_match_the_protocol_is_processing_limit(int exitCode, string output)
    {
        var ex = Assert.Throws<PdfRejectedException>(
            () => PdfWorkerProtocol.Interpret(exitCode, Encoding.UTF8.GetBytes(output), Limits));

        Assert.Equal(PdfRejectionReason.ProcessingLimit, ex.Reason);
    }

    [Fact]
    public void Worker_side_round_trips_pages_and_rejections_through_the_protocol()
    {
        var limits = new PdfExtractionLimits(MaxPages: 10, MaxExtractedChars: 10_000);
        string[] args = [.. PdfWorkerProtocol.BuildArguments(limits, maxFileBytes: 1024 * 1024, timeoutSeconds: 20)];

        var (okExit, okOutput) = RunWorker(args, TestPdfs.Build("primeira", "segunda"));
        var pages = PdfWorkerProtocol.Interpret(okExit, okOutput, limits).Pages;
        Assert.Equal([1, 2], pages.Select(page => page.PageNumber));
        Assert.Contains("segunda", pages[1].Text, StringComparison.Ordinal);

        var (rejectedExit, rejectedOutput) = RunWorker(args, TestPdfs.Malformed());
        var ex = Assert.Throws<PdfRejectedException>(() => PdfWorkerProtocol.Interpret(rejectedExit, rejectedOutput, limits));
        Assert.Equal(PdfRejectionReason.Malformed, ex.Reason);
    }

    [Fact]
    public void Worker_refuses_input_above_the_file_limit_and_bad_arguments()
    {
        var limits = new PdfExtractionLimits(MaxPages: 10, MaxExtractedChars: 10_000);
        string[] args = [.. PdfWorkerProtocol.BuildArguments(limits, maxFileBytes: 100, timeoutSeconds: 20)];

        Assert.Equal(PdfWorkerProtocol.ExitUsage, RunWorker(args, new byte[101]).ExitCode);
        Assert.Equal(PdfWorkerProtocol.ExitUsage, RunWorker(["--max-pages", "-1"], []).ExitCode);
    }

    [Theory]
    [InlineData(2, 192, null)]
    [InlineData(2, 192, 4L * 1024 * 1024 * 1024)]
    public void Memory_budget_passes_when_api_heap_and_workers_fit(int uploads, int workerHeapMb, long? containerLimit)
    {
        var upload = new UploadOptions { MaxConcurrentUploads = uploads, WorkerHeapLimitMb = workerHeapMb };
        ProcessPdfTextExtractor.EnsureMemoryBudget(upload, containerLimit, apiHeapLimitBytes: 256L * 1024 * 1024);
        ProcessPdfTextExtractor.EnsureMemoryBudget(upload, 1024L * 1024 * 1024, apiHeapLimitBytes: 256L * 1024 * 1024);
    }

    [Theory]
    [InlineData(3, 192, 256)]
    [InlineData(2, 256, 256)]
    [InlineData(2, 192, 768)]
    public void Memory_budget_refuses_to_start_when_workers_do_not_fit(int uploads, int workerHeapMb, int apiHeapMb)
    {
        var upload = new UploadOptions { MaxConcurrentUploads = uploads, WorkerHeapLimitMb = workerHeapMb };
        Assert.Throws<InvalidOperationException>(() => ProcessPdfTextExtractor.EnsureMemoryBudget(
            upload, containerLimitBytes: 1024L * 1024 * 1024, apiHeapLimitBytes: apiHeapMb * 1024L * 1024));
    }

    private static (int ExitCode, byte[] Output) RunWorker(string[] args, byte[] input)
    {
        using var stdin = new MemoryStream(input);
        using var stdout = new MemoryStream();
        var exitCode = PdfWorker.Run(args, stdin, stdout);
        return (exitCode, stdout.ToArray());
    }
}
