using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SapNwRfc.Exceptions;

namespace SapAbapProject.McpServer;

/// <summary>
/// MCP request filters shared by every tool and resource. They log each call
/// with its arguments and duration, and convert SAP and validation errors into
/// error results whose text the agent can act on. Without them the SDK reports
/// every exception as "An error occurred invoking 'X'".
/// </summary>
internal static class SapRequestFilters
{
    private const int MaxLoggedArgumentChars = 2000;
    private static long s_callCounter;

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> CallTool(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            var logger = CreateLogger(context.Services);
            var toolName = context.Params?.Name ?? "(unknown)";
            var callId = Interlocked.Increment(ref s_callCounter);

            // sap_execute_rfc and the repository write tools may change SAP, so they stand out in the log.
            logger.Log(
                toolName == "sap_execute_rfc" || SapWriteTools.ToolNames.Contains(toolName) ? LogLevel.Warning : LogLevel.Information,
                "[#{CallId}] {Tool} args={Arguments}",
                callId,
                toolName,
                FormatArguments(context.Params?.Arguments));

            var stopwatch = Stopwatch.StartNew();
            try
            {
                var result = await next(context, cancellationToken);
                logger.LogInformation(
                    "[#{CallId}] {Tool} completed in {ElapsedMs} ms, isError={IsError}",
                    callId,
                    toolName,
                    stopwatch.ElapsedMilliseconds,
                    result.IsError == true);
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogInformation("[#{CallId}] {Tool} cancelled after {ElapsedMs} ms", callId, toolName, stopwatch.ElapsedMilliseconds);
                throw;
            }
            catch (Exception ex)
            {
                var message = Describe(toolName, ex);
                if (ex is SapException or ArgumentException or McpException)
                {
                    logger.LogWarning(
                        "[#{CallId}] {Tool} failed in {ElapsedMs} ms: {ErrorMessage}",
                        callId,
                        toolName,
                        stopwatch.ElapsedMilliseconds,
                        message);
                }
                else
                {
                    logger.LogError(
                        ex,
                        "[#{CallId}] {Tool} failed in {ElapsedMs} ms",
                        callId,
                        toolName,
                        stopwatch.ElapsedMilliseconds);
                }

                return new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = message }],
                };
            }
        };

    public static McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> ReadResource(
        McpRequestHandler<ReadResourceRequestParams, ReadResourceResult> next) =>
        async (context, cancellationToken) =>
        {
            var logger = CreateLogger(context.Services);
            var uri = context.Params?.Uri ?? "(unknown)";
            var stopwatch = Stopwatch.StartNew();
            logger.LogInformation("Resource read {Uri}", uri);
            try
            {
                var result = await next(context, cancellationToken);
                logger.LogInformation("Resource read {Uri} completed in {ElapsedMs} ms", uri, stopwatch.ElapsedMilliseconds);
                return result;
            }
            catch (Exception ex) when (ex is SapException or ArgumentException)
            {
                var message = Describe(uri, ex);
                logger.LogWarning("Resource read {Uri} failed in {ElapsedMs} ms: {ErrorMessage}", uri, stopwatch.ElapsedMilliseconds, message);
                throw new McpException(message, ex);
            }
        };

    private static string Describe(string operation, Exception exception) => exception switch
    {
        SapException sapException => SapErrorFormatter.Format(operation, sapException),
        ArgumentException => $"Invalid request for {operation}: {exception.Message}",
        McpException => exception.Message,
        _ => $"{operation} failed with {exception.GetType().Name}: {exception.Message}",
    };

    private static ILogger CreateLogger(IServiceProvider? services) =>
        services?.GetService<ILoggerFactory>()?.CreateLogger("SapTools")
        ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private static string FormatArguments(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
            return "{}";

        var json = JsonSerializer.Serialize(arguments, McpJsonUtilities.DefaultOptions);
        return json.Length <= MaxLoggedArgumentChars
            ? json
            : json.Substring(0, MaxLoggedArgumentChars) + $"... ({json.Length} chars)";
    }
}
