namespace Doska.Domain.Entities;

/// <summary>Запрошенное действие несовместимо с текущим статусом объявления.</summary>
public sealed class InvalidAdTransitionException(string message) : InvalidOperationException(message);
