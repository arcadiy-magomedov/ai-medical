using Microsoft.Extensions.Logging;

namespace AiMedical.Bot.Host.Observability;

/// <summary>
/// Wraps an <see cref="ILoggerProvider"/> so every formatted log message and exception message is scrubbed by <see cref="BotSecretRedactor"/>.
/// </summary>
internal sealed class RedactingLoggerProvider : ILoggerProvider
{
    private readonly ILoggerProvider _innerProvider;
    private readonly BotSecretRedactor _redactor;
    private readonly bool _disposeInner;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedactingLoggerProvider"/> class.
    /// </summary>
    /// <param name="innerProvider">Underlying logger provider.</param>
    /// <param name="redactor">Secret redactor instance.</param>
    /// <param name="disposeInner">True to dispose <paramref name="innerProvider"/> when this provider is disposed.</param>
    public RedactingLoggerProvider(ILoggerProvider innerProvider, BotSecretRedactor redactor, bool disposeInner = true)
    {
        ArgumentNullException.ThrowIfNull(innerProvider);
        ArgumentNullException.ThrowIfNull(redactor);
        _innerProvider = innerProvider;
        _redactor = redactor;
        _disposeInner = disposeInner;
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) =>
        new RedactingLogger(_innerProvider.CreateLogger(categoryName), _redactor);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposeInner)
        {
            _innerProvider.Dispose();
        }
    }

    private sealed class RedactingLogger(ILogger inner, BotSecretRedactor redactor) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            if (state is string textState)
            {
                return inner.BeginScope(redactor.Redact(textState));
            }

            return inner.BeginScope(state);
        }

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!inner.IsEnabled(logLevel))
            {
                return;
            }

            string formatted = formatter(state, exception);
            string scrubbedMessage = redactor.Redact(formatted);
            Exception? safeException = exception is null
                ? null
                : new InvalidOperationException(redactor.RedactException(exception));

            inner.Log(
                logLevel,
                eventId,
                scrubbedMessage,
                safeException,
                static (msg, _) => msg);
        }
    }
}
