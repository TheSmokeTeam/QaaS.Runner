using Microsoft.Extensions.Logging;

namespace QaaS.Runner.Sessions.Tests.Actions.Utils;

internal sealed class ActionLog : ILogger
{
    public List<string> Info { get; } = [];
    public List<string> Debug { get; } = [];
    public List<(LogLevel Level, Exception? Exception, string Message)> Problems { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel level) => level >= LogLevel.Debug;

    public void Log<TState>(
        LogLevel level,
        EventId id,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        if (level == LogLevel.Debug)
            Debug.Add(formatter(state, exception));
        if (level == LogLevel.Information)
            Info.Add(formatter(state, exception));
        if (level >= LogLevel.Warning)
            Problems.Add((level, exception, formatter(state, exception)));
    }
}
