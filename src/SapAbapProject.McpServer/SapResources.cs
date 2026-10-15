using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;

namespace SapAbapProject.McpServer;

/// <summary>
/// MCP resources: a usage guide, the connection target, and URI templates that
/// expose dictionary objects and ABAP source as readable documents. Clients
/// such as Eclipse Copilot attach these as context instead of calling tools.
/// </summary>
[McpServerResourceType]
public sealed class SapResources
{
    private static readonly JsonSerializerOptions JsonOptions = new(McpJsonUtilities.DefaultOptions)
    {
        WriteIndented = true,
    };

    private readonly IAbapExtractor _extractor;
    private readonly SapConnectionSettings _settings;

    public SapResources(IAbapExtractor extractor, SapConnectionSettings settings)
    {
        _extractor = extractor;
        _settings = settings;
    }

    [McpServerResource(UriTemplate = "sap://guide", Name = "sap_usage_guide", Title = "SAP MCP usage guide", MimeType = "text/markdown")]
    [Description("How to use this server's tools effectively and safely: tool selection, RFC_READ_TABLE limits, WHERE syntax, and rules for executing BAPIs.")]
    public static string UsageGuide() => SapUsageGuide.Markdown;

    [McpServerResource(UriTemplate = "sap://system", Name = "sap_system", Title = "Connected SAP system", MimeType = "application/json")]
    [Description("The SAP system, client, user, and languages this server is connected to. Credentials are never included.")]
    public string SystemInfo() => JsonSerializer.Serialize(
        new
        {
            target = _settings.ToDisplayString(),
            client = _settings.Client,
            user = _settings.User,
            logonLanguage = _settings.Language,
            descriptionLanguages = _settings.DescriptionLanguages,
            sapRouter = !string.IsNullOrEmpty(_settings.SapRouter),
            serverVersion = typeof(SapResources).Assembly.GetName().Version?.ToString(),
        },
        JsonOptions);

    [McpServerResource(UriTemplate = "sap://table/{name}", Name = "sap_table", Title = "Table definition", MimeType = "text/x-abap")]
    [Description("Transparent table definition with its field list.")]
    public async Task<string> Table(string name, CancellationToken cancellationToken) =>
        Source(await _extractor.GetTableAsync(name, cancellationToken), "Table", name, "sap_list_tables");

    [McpServerResource(UriTemplate = "sap://structure/{name}", Name = "sap_structure", Title = "Structure definition", MimeType = "text/x-abap")]
    [Description("ABAP Dictionary structure definition with its components.")]
    public async Task<string> Structure(string name, CancellationToken cancellationToken) =>
        Source(await _extractor.GetStructureAsync(name, cancellationToken), "Structure", name, "sap_list_dictionary_objects");

    [McpServerResource(UriTemplate = "sap://data-element/{name}", Name = "sap_data_element", Title = "Data element", MimeType = "text/x-abap")]
    [Description("Data element definition, labels, and domain.")]
    public async Task<string> DataElement(string name, CancellationToken cancellationToken) =>
        Source(await _extractor.GetDataElementAsync(name, cancellationToken), "Data element", name, "sap_list_dictionary_objects");

    [McpServerResource(UriTemplate = "sap://domain/{name}", Name = "sap_domain", Title = "Domain", MimeType = "text/x-abap")]
    [Description("Domain definition and fixed values.")]
    public async Task<string> Domain(string name, CancellationToken cancellationToken) =>
        Source(await _extractor.GetDomainAsync(name, cancellationToken), "Domain", name, "sap_list_dictionary_objects");

    [McpServerResource(UriTemplate = "sap://function/{name}", Name = "sap_function_module", Title = "Function module source", MimeType = "text/x-abap")]
    [Description("Function module source code with its signature header.")]
    public async Task<string> FunctionModule(string name, CancellationToken cancellationToken) =>
        Source(await _extractor.GetFunctionModuleAsync(name, cancellationToken), "Function module", name, "sap_list_function_modules");

    [McpServerResource(UriTemplate = "sap://program/{name}", Name = "sap_program", Title = "Program or include source", MimeType = "text/x-abap")]
    [Description("Source code of an ABAP report or include.")]
    public async Task<string> Program(string name, CancellationToken cancellationToken) =>
        (await _extractor.GetAbapSourceAsync(name, "program", cancellationToken))?.Source
            ?? throw SapTools.NotFound("Program", name, "sap_list_repository_objects (objectType PROG)");

    [McpServerResource(UriTemplate = "sap://rfc/{name}", Name = "sap_rfc_definition", Title = "RFC interface", MimeType = "application/json")]
    [Description("Live RFC metadata (parameters, types, exceptions) of a remote-enabled function module.")]
    public async Task<string> RfcDefinition(string name, CancellationToken cancellationToken) =>
        JsonSerializer.Serialize(await _extractor.GetRfcFunctionDefinitionAsync(name, cancellationToken), JsonOptions);

    private static string Source(AbapObject? obj, string kind, string name, string searchTool) =>
        obj?.SourceCode ?? throw SapTools.NotFound(kind, name, searchTool);
}
