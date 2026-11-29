using Microsoft.Extensions.Logging;

namespace TimeKeeper.Service;

// Logger fichier minimaliste. Rotation daily.
public static class FileLoggerExtensions
{
    public static ILoggingBuilder AddFile(this ILoggingBuilder builder, string pathPattern)
    {
        builder.AddProvider(new FileLoggerProvider(pathPattern));
        return builder;
    }
}

internal sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _pattern;
    private readonly Lock _gate = new();

    public FileLoggerProvider(string pattern)
    {
        _pattern = pattern;
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, _pattern, _gate);

    public void Dispose() { }
}

internal sealed class FileLogger : ILogger
{
    private readonly string _category;
    private readonly string _pattern;
    private readonly Lock _gate;

    public FileLogger(string category, string pattern, Lock gate)
    {
        _category = category;
        _pattern = pattern;
        _gate = gate;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        var line = $"{DateTime.UtcNow:O} [{logLevel}] {_category}: {formatter(state, exception)}";
        if (exception is not null) line += $"{Environment.NewLine}{exception}";

        var path = _pattern.Replace("{Date}", DateTime.UtcNow.ToString("yyyyMMdd"));
        lock (_gate)
        {
            try
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch
            {
                // silent — pas de spiral de log quand on log le log
            }
        }
    }
}
