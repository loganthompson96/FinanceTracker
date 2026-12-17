namespace FinanceTracker.Infrastructure.Providers;

/// <summary>A provider failure whose message is safe to show the user (never contains secrets).</summary>
public sealed class ProviderException : Exception
{
    public ProviderException(string message) : base(message) { }
    public ProviderException(string message, Exception inner) : base(message, inner) { }
    public ProviderException() { }
}

public static class ProviderErrors
{
    /// <summary>
    /// Network-level failures, including the resilience pipeline giving up (timeout, open circuit),
    /// which should degrade a sync gracefully rather than fail the request.
    /// </summary>
    public static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or Polly.ExecutionRejectedException;

    /// <summary>Any failure a provider sync should record and survive.</summary>
    public static bool IsRecoverable(Exception ex) =>
        IsTransient(ex) || ex is ProviderException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or OverflowException;
}
