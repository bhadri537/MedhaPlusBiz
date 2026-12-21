namespace MedhaPlus.Core;

/// <summary>Input or business-rule violation. Mapped to HTTP 400.</summary>
public class ValidationException(string message) : Exception(message);

/// <summary>Mapped to HTTP 404.</summary>
public class NotFoundException(string message) : Exception(message);

/// <summary>Operation not allowed in the current state. Mapped to HTTP 409.</summary>
public class ConflictException(string message) : Exception(message);

public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
