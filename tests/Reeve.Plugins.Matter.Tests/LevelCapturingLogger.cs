using Microsoft.Extensions.Logging;

namespace Reeve.Plugins.Matter.Tests;

internal sealed class LevelCapturingLogger : ILogger
{
    private readonly List<(LogLevel level, string message)> _entries;

    public LevelCapturingLogger(List<(LogLevel level, string message)> entries) => _entries = entries;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        LoggedSecrets.Check(state);
        var msg = formatter(state, exception);
        _entries.Add((logLevel, msg));
        if (state is not null)
            _entries.Add((logLevel, state.ToString() ?? string.Empty));
        if (exception is not null)
            _entries.Add((LogLevel.Error, exception.ToString()));
    }
}
