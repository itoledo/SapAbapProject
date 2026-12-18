using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace SapAbapProject.McpServer;

/// <summary>
/// Registers the MCP tools. Read tools come from the assembly scan (classes marked
/// with McpServerToolType); the write tools in <see cref="SapWriteTools"/> carry no
/// such marker and are added only when writes are allowed, so they are absent from
/// tools/list otherwise.
/// </summary>
internal static class SapToolRegistration
{
    public static IMcpServerBuilder WithSapTools(
        this IMcpServerBuilder builder,
        bool allowWrite,
        JsonSerializerOptions serializerOptions)
    {
        builder.WithToolsFromAssembly(typeof(SapTools).Assembly, serializerOptions);
        if (allowWrite)
            builder.WithTools<SapWriteTools>(serializerOptions);
        return builder;
    }
}
