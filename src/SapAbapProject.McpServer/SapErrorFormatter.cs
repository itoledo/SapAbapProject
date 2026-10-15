using System.Text;
using SapAbapProject.RfcExtractor;
using SapNwRfc.Exceptions;

namespace SapAbapProject.McpServer;

/// <summary>
/// Turns SAP RFC errors into messages an agent can act on: the RFC result code,
/// the ABAP exception key (which RFC_READ_TABLE and most BAPIs raise without a
/// message text), the T100 message, and a hint about what to do next.
/// </summary>
internal static class SapErrorFormatter
{
    private static readonly Dictionary<string, string> ExceptionHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FIELD_NOT_VALID"] = "At least one requested field does not exist in the table. Call sap_get_table to see the field list.",
        ["TABLE_NOT_AVAILABLE"] = "The table or view does not exist, is not active, or cannot be read with RFC_READ_TABLE.",
        ["TABLE_WITHOUT_DATA"] = "The object is a structure without a database table. Use sap_get_structure to read its definition.",
        ["OPTION_NOT_VALID"] = "The WHERE clause is not valid ABAP SQL. Use single-quoted literals and fields of the table, e.g. \"BUKRS = '1000'\".",
        ["DATA_BUFFER_EXCEEDED"] = "The selected fields exceed RFC_READ_TABLE's 512-character row. Request fewer or narrower fields.",
        ["NOT_AUTHORIZED"] = "The SAP user is not authorized to read this table (S_TABU_DIS / S_TABU_NAM).",
        ["FU_NOT_FOUND"] = "The function module does not exist in this system.",
        ["FUNCTION_NOT_FOUND"] = "The function module does not exist in this system.",
        ["NOT_FOUND"] = "The requested object was not found.",
        ["CALL_FUNCTION_NOT_REMOTE"] = "The function module is not remote-enabled and cannot be called over RFC.",
        ["SAPSQL_PARSE_ERROR"] = "The WHERE clause could not be parsed and caused a short dump. Fix the syntax before retrying.",
    };

    public static string Format(string toolName, SapException exception)
    {
        var info = exception.ErrorInfo;
        var key = SapErrorClassifier.GetAbapExceptionKey(exception);
        var message = info?.Message?.Trim();

        var builder = new StringBuilder();
        builder.Append($"SAP error in {toolName}: {exception.ResultCode}");
        if (key is not null)
            builder.Append($", ABAP exception {key}");
        builder.Append('.');
        if (!string.IsNullOrEmpty(message) && !string.Equals(message, key, StringComparison.OrdinalIgnoreCase))
            builder.Append($" Message: {message}.");

        var messageClass = info?.AbapMessageClass?.Trim();
        if (!string.IsNullOrEmpty(messageClass))
        {
            var variables = new[] { info!.AbapMessageV1, info.AbapMessageV2, info.AbapMessageV3, info.AbapMessageV4 }
                .Select(value => value?.Trim())
                .Where(value => !string.IsNullOrEmpty(value));
            builder.Append($" T100 message {messageClass} {info.AbapMessageType?.Trim()}{info.AbapMessageNumber?.Trim()}");
            var joined = string.Join(", ", variables);
            if (joined.Length > 0)
                builder.Append($" ({joined})");
            builder.Append('.');
            if (exception.ResultCode == SapResultCode.AbapException)
                builder.Append(" Note: for ABAP exceptions the T100 message can be left over from an earlier call; rely on the exception key.");
        }

        var hint = GetHint(exception, key);
        if (hint is not null)
            builder.Append(' ').Append(hint);

        return builder.ToString();
    }

    private static string? GetHint(SapException exception, string? key)
    {
        if (key is not null && ExceptionHints.TryGetValue(key, out var exceptionHint))
        {
            return exception.ResultCode == SapResultCode.AbapRuntimeFailure
                ? $"{exceptionHint} The short dump closed the SAP session; the server reconnects on the next call."
                : exceptionHint;
        }

        return exception.ResultCode switch
        {
            SapResultCode.LogonFailure =>
                "Logon failed. Check SAP_USER / SAP_PASSWORD in the MCP server configuration. Do not retry repeatedly: the SAP user may get locked.",
            SapResultCode.AbapRuntimeFailure =>
                "The call caused an ABAP short dump (see transaction ST22). The SAP session was closed and the server reconnects on the next call. Do not repeat the same request unchanged.",
            SapResultCode.CommunicationFailure or SapResultCode.Closed or SapResultCode.InvalidHandle =>
                "The connection to SAP was lost. The server reconnects automatically on the next call; if it keeps failing, SAP or the SAProuter is unreachable. This error says nothing about the request's business logic.",
            SapResultCode.Timeout or SapResultCode.Canceled =>
                "The call was cancelled or timed out. The server reconnects on the next call.",
            SapResultCode.AuthorizationFailure =>
                "The SAP user is missing an authorization (for RFC calls usually S_RFC).",
            SapResultCode.AbapException =>
                "The called function module raised this exception. Check the function's exception list with sap_get_rfc_definition or sap_get_function_module.",
            _ => null,
        };
    }
}
