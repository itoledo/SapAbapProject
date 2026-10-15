using SapNwRfc.Exceptions;

namespace SapAbapProject.RfcExtractor;

/// <summary>
/// Classifies <see cref="SapException"/>s so callers can decide whether the
/// underlying RFC connection is still usable and whether a call may be retried.
/// </summary>
public static class SapErrorClassifier
{
    /// <summary>
    /// True when the RFC connection can no longer be used after this error.
    /// ABAP short dumps (<see cref="SapResultCode.AbapRuntimeFailure"/>) also
    /// close the session on the SAP side, so they count as a lost connection.
    /// </summary>
    public static bool IsConnectionLost(SapException exception) =>
        exception is SapCommunicationFailedException ||
        exception.ResultCode is SapResultCode.CommunicationFailure
            or SapResultCode.InvalidHandle
            or SapResultCode.Closed
            or SapResultCode.AbapRuntimeFailure
            or SapResultCode.Timeout
            or SapResultCode.Canceled;

    /// <summary>
    /// True when the error most likely came from a connection that died while
    /// idle (network reset, SAProuter timeout, server-side close), so the same
    /// request can safely be repeated once on a fresh connection. Short dumps
    /// are excluded: they are caused by the request itself and would repeat.
    /// </summary>
    public static bool IsStaleConnection(SapException exception) =>
        exception is SapCommunicationFailedException ||
        exception.ResultCode is SapResultCode.CommunicationFailure
            or SapResultCode.InvalidHandle
            or SapResultCode.Closed;

    /// <summary>
    /// ABAP exception key raised by the called function module (for example
    /// <c>FIELD_NOT_VALID</c> from RFC_READ_TABLE), or null when not available.
    /// </summary>
    public static string? GetAbapExceptionKey(SapException exception)
    {
        var key = exception.ErrorInfo?.Key?.Trim();
        return string.IsNullOrEmpty(key) ? null : key;
    }

    /// <summary>True when the called function module raised the given ABAP exception.</summary>
    public static bool HasAbapException(SapException exception, string key) =>
        string.Equals(GetAbapExceptionKey(exception), key, StringComparison.OrdinalIgnoreCase);
}
