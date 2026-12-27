using System.Collections.Concurrent;
using Doska.Application.Abstractions;

namespace Doska.Tests;

/// <summary>Запоминает письма вместо реальной отправки: позволяет проверять адресата и тему.</summary>
public sealed class CapturingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<SentEmail> _messages = new();
    private readonly ConcurrentDictionary<string, byte> _failedDeliveries = new();

    /// <summary>Отправленные письма.</summary>
    public IReadOnlyCollection<SentEmail> Messages => _messages.ToArray();

    public void FailNextDeliveryTo(string email) => _failedDeliveries.TryAdd(email, 0);

    /// <inheritdoc />
    public Task SendAsync(string email, string subject, string body, CancellationToken cancellationToken = default)
    {
        if (_failedDeliveries.TryRemove(email, out _))
        {
            throw new IOException("Сбой отправки письма для проверки повторной попытки.");
        }

        _messages.Enqueue(new SentEmail(email, subject, body));
        return Task.CompletedTask;
    }

    /// <summary>Очищает собранные письма.</summary>
    public void Clear()
    {
        while (_messages.TryDequeue(out _))
        {
        }
    }

    /// <summary>Отправленное письмо.</summary>
    public sealed record SentEmail(string Email, string Subject, string Body);
}
