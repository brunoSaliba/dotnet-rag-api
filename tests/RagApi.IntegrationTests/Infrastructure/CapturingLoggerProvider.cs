using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace RagApi.IntegrationTests.Infrastructure;

/// <summary>Um evento de log com os campos estruturados e os scopes ativos (ex.: RequestId do ASP.NET Core).</summary>
internal sealed record LogEntry(
    string Category,
    LogLevel Level,
    IReadOnlyDictionary<string, object?> Fields,
    IReadOnlyDictionary<string, object?> Scopes);

/// <summary>Guarda toda linha de log (mensagem + exceção) para os testes procurarem vazamentos (I7).</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public ConcurrentQueue<string> Lines { get; } = new();

    public ConcurrentQueue<LogEntry> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    private static void Collect(object? state, Dictionary<string, object?> into)
    {
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (var (key, value) in pairs)
            {
                into[key] = value;
            }
        }
    }

    private sealed class CapturingLogger(CapturingLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => provider._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var fields = new Dictionary<string, object?>();
            Collect(state, fields);
            var scopes = new Dictionary<string, object?>();
            var scopeText = new System.Text.StringBuilder();
            provider._scopes.ForEachScope(
                (scope, _) =>
                {
                    Collect(scope, scopes);
                    scopeText.Append(' ').Append(scope);
                },
                (object?)null);

            provider.Entries.Enqueue(new LogEntry(category, logLevel, fields, scopes));
            provider.Lines.Enqueue($"{formatter(state, exception)} {exception}{scopeText}");
        }
    }
}
