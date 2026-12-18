using System.ComponentModel;
using ModelContextProtocol.Server;
using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;

namespace SapAbapProject.McpServer;

/// <summary>
/// Read-only syntax check. Always available, also when the write tools are disabled.
/// </summary>
[McpServerToolType]
public sealed class SapSyntaxTools
{
    private readonly IAbapRepositoryWriter _writer;

    public SapSyntaxTools(IAbapRepositoryWriter writer)
    {
        _writer = writer;
    }

    [McpServerTool(Name = "sap_check_syntax", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Runs the ABAP syntax check (RFC_PROGRAM_CHECK_SYNTAX) and returns errors and warnings with include, line, and column. Nothing is saved. " +
        "Without source it checks the stored object: a report (kind 'program'), an include within its main program, a function module, or a whole function group. " +
        "With source it checks that candidate text in place of the stored one, e.g. before sap_update_source. For kind 'function_module' the source is the body. " +
        "Limit: RFC_PROGRAM_CHECK_SYNTAX only accepts lines of up to 72 characters, for the candidate and for the main program.")]
    public async Task<SyntaxCheckResult> SapCheckSyntax(
        [Description("Program, include, function module, or function group name.")] string name,
        [Description("One of: program, include, function_module, function_group.")] string kind,
        CancellationToken cancellationToken,
        [Description("Optional candidate source to check instead of the stored source.")] string? source = null,
        [Description("Only for kind 'include': the main program to check it in. Default: found automatically.")] string? mainProgram = null) =>
        await SapWriteTools.Guard(() => _writer.CheckSyntaxAsync(
            new SyntaxCheckRequest(name, kind, source, string.IsNullOrWhiteSpace(mainProgram) ? null : mainProgram),
            cancellationToken));
}
