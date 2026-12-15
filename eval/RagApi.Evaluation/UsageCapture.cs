using Microsoft.Extensions.Logging;

namespace RagApi.Evaluation;

/// <summary>
/// Soma os eventos de uso de IA da API (categoria <c>RagApi.Ai.Usage</c>, FEAT-008): tokens e custo reais do run.
/// Dos demais logs da API, só Warning ou acima das categorias RagApi.* vão ao console (sem exceção): as mensagens da API já são escritas sem
/// segredo nem conteúdo (I7), e é por elas que se vê, por exemplo, que o provedor recusou a chave.
/// </summary>
internal sealed class UsageCapture : ILoggerProvider
{
    private long _input;
    private long _output;
    private decimal _cost;
    private readonly Lock _lock = new();

    public (long Input, long Output, decimal Cost) Totals
    {
        get
        {
            lock (_lock)
            {
                return (_input, _output, _cost);
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private void Add(IReadOnlyList<KeyValuePair<string, object?>> fields)
    {
        lock (_lock)
        {
            foreach (var (key, value) in fields)
            {
                switch (key)
                {
                    case "InputTokens" when value is long tokens: _input += tokens; break;
                    case "OutputTokens" when value is long tokens: _output += tokens; break;
                    case "EstimatedCostUsd" when value is decimal cost: _cost += cost; break;
                }
            }
        }
    }

    private sealed class Logger(UsageCapture owner, string category) : ILogger
    {
        private readonly bool _usage = category == "RagApi.Ai.Usage";

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            _usage ? logLevel >= LogLevel.Information : logLevel >= LogLevel.Warning && category.StartsWith("RagApi.", StringComparison.Ordinal);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            if (_usage)
            {
                if (state is IReadOnlyList<KeyValuePair<string, object?>> fields)
                {
                    owner.Add(fields);
                }

                return;
            }

            // Só a mensagem formatada; a exceção pode carregar o corpo de erro do provedor.
            Console.Error.WriteLine($"[API {logLevel}] {category}: {formatter(state, null)}");
        }
    }
}
