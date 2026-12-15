using System.Runtime.InteropServices;

namespace RagApi.Infrastructure.Pdf.Worker;

/// <summary>
/// Executável e argumentos fixos que iniciam o worker. Os argumentos do protocolo são acrescentados por chamada.
/// </summary>
public sealed record PdfWorkerCommand(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>
    /// <c>dotnet exec</c> sobre a dll da aplicação, com runtimeconfig e deps explícitos e caminhos absolutos.
    /// Funciona igual no container, no IDE e no host de testes (onde o processo atual não é o <c>dotnet</c>).
    /// </summary>
    public static PdfWorkerCommand ForApp(string appDllPath, string? dotnetPathOverride)
    {
        var dll = Path.GetFullPath(appDllPath);
        var runtimeConfig = Path.ChangeExtension(dll, ".runtimeconfig.json");
        var deps = Path.ChangeExtension(dll, ".deps.json");
        var dotnet = string.IsNullOrWhiteSpace(dotnetPathOverride) ? FindMuxer() : Path.GetFullPath(dotnetPathOverride);

        foreach (var file in new[] { dll, runtimeConfig, deps, dotnet })
        {
            if (!File.Exists(file))
            {
                throw new InvalidOperationException($"Arquivo necessário ao worker de PDF não encontrado: {file}");
            }
        }

        return new PdfWorkerCommand(
            dotnet,
            ["exec", "--runtimeconfig", runtimeConfig, "--depsfile", deps, dll, PdfWorkerProtocol.WorkerFlag]);
    }

    /// <summary>
    /// O muxer fica 3 níveis acima do diretório do runtime (<c>dotnet/shared/Microsoft.NETCore.App/&lt;versão&gt;</c>).
    /// <c>DOTNET_HOST_PATH</c> é a reserva, presente quando o processo foi iniciado pelo CLI.
    /// </summary>
    private static string FindMuxer()
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var candidate = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", name));
        if (File.Exists(candidate))
        {
            return candidate;
        }

        return Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath ? hostPath : candidate;
    }
}
