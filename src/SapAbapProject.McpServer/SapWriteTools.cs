using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;
using SapAbapProject.RfcExtractor.Writing;

namespace SapAbapProject.McpServer;

/// <summary>
/// Tools that create, change, or delete ABAP repository objects. Deliberately NOT
/// marked with <see cref="McpServerToolTypeAttribute"/>: the assembly scan skips this
/// class, and <see cref="SapToolRegistration"/> adds it only when SAP_ALLOW_WRITE is set,
/// so clients without write access never see these tools.
/// </summary>
public sealed class SapWriteTools
{
    public static readonly IReadOnlyCollection<string> ToolNames =
    [
        "sap_create_program",
        "sap_update_source",
        "sap_create_function_group",
        "sap_put_function_module",
        "sap_delete_object",
        "sap_put_domain",
        "sap_put_data_element",
        "sap_put_structure",
        "sap_put_table",
        "sap_put_table_type",
    ];

    private const string Scope =
        "Only customer objects (name starting with Z or Y) in local packages (name starting with $, default $TMP) can be written; there is no transport support. ";

    private readonly IAbapRepositoryWriter _writer;

    public SapWriteTools(IAbapRepositoryWriter writer)
    {
        _writer = writer;
    }

    [McpServerTool(Name = "sap_create_program", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Creates a new ABAP report or include and saves it active. " + Scope +
        "Fails if the program already exists (use sap_update_source to change it). Reports are syntax-checked after creation and the diagnostics are returned; " +
        "includes are checked later within their main program. Source lines may be up to 255 characters.")]
    public Task<RepositoryWriteResult> SapCreateProgram(
        [Description("Program name, e.g. 'ZMY_REPORT' or 'ZMY_REPORT_F01'.")] string name,
        [Description("Title (short description), at most 70 characters.")] string title,
        [Description("Complete ABAP source. A report starts with a REPORT statement.")] string source,
        CancellationToken cancellationToken,
        [Description("'report' (default) or 'include'.")] string kind = "report",
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.CreateProgramAsync(new ProgramCreateRequest(name, title, source, kind, package), cancellationToken));

    [McpServerTool(Name = "sap_update_source", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Replaces the complete source of a report, an include (including function group includes such as LZFOOTOP or LZFOOF01), or the body of a function module, and saves it active. " + Scope +
        "The new source is syntax-checked BEFORE saving; on errors nothing is saved and the diagnostics are returned (saved=false) unless force=true. " +
        "For kind 'function_module' pass only the body between the interface comment and ENDFUNCTION (a complete FUNCTION ... ENDFUNCTION block is also accepted); " +
        "the FUNCTION line and the interface are kept. To change parameters use sap_put_function_module instead. " +
        "Read the current source with sap_get_abap_source first and send the full new text.")]
    public Task<RepositoryWriteResult> SapUpdateSource(
        [Description("Program, include, or function module name.")] string name,
        [Description("One of: program, include, function_module.")] string kind,
        [Description("Complete new source (lines up to 255 characters; the pre-save syntax check needs lines of at most 72 characters).")] string source,
        CancellationToken cancellationToken,
        [Description("Save even if the syntax check reports errors or cannot run. Default false.")] bool force = false,
        [Description("Only for kind 'include': main program used for the syntax check. Default: found automatically.")] string? mainProgram = null) =>
        Guard(() => _writer.UpdateSourceAsync(new SourceUpdateRequest(name, kind, source, force, NullIfBlank(mainProgram)), cancellationToken));

    [McpServerTool(Name = "sap_create_function_group", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true, UseStructuredContent = true)]
    [Description("Creates a new function group (with its TOP include and main program SAPL<name>). " + Scope + "Then add function modules with sap_put_function_module.")]
    public Task<RepositoryWriteResult> SapCreateFunctionGroup(
        [Description("Function group name, at most 26 characters, e.g. 'ZMY_GROUP'.")] string name,
        [Description("Short text, at most 74 characters.")] string shortText,
        CancellationToken cancellationToken,
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.CreateFunctionGroupAsync(new FunctionGroupCreateRequest(name, shortText, package), cancellationToken));

    [McpServerTool(Name = "sap_put_function_module", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Creates a function module, or replaces an existing one INCLUDING its interface (SAP has no RFC to change an interface, so the module is deleted and inserted again; " +
        "if the insert fails the previous version is restored). " + Scope +
        "The function group must exist (sap_create_function_group). The source is the body only: SAP generates the FUNCTION line, the interface comment, and ENDFUNCTION. " +
        "Body lines may be at most 72 characters. Remote-enabled modules must pass IMPORTING/EXPORTING/CHANGING parameters by value with Dictionary types. " +
        "After the call the SAP session is renewed so the new module can be called at once. To change only the body, sap_update_source is cheaper.")]
    public Task<RepositoryWriteResult> SapPutFunctionModule(
        [Description("Function module name, e.g. 'Z_MY_FUNCTION'.")] string name,
        [Description("Existing function group.")] string functionGroup,
        [Description("Short text, at most 74 characters.")] string shortText,
        [Description("Body source (without FUNCTION/ENDFUNCTION), lines up to 72 characters.")] string source,
        CancellationToken cancellationToken,
        [Description("Remote-enabled (callable over RFC). Default false.")] bool remoteEnabled = false,
        [Description("IMPORTING parameters.")] FunctionParameterInput[]? importing = null,
        [Description("EXPORTING parameters (no optional/default).")] FunctionParameterInput[]? exporting = null,
        [Description("CHANGING parameters.")] FunctionParameterInput[]? changing = null,
        [Description("TABLES parameters. A bare type name means STRUCTURE <name>; use 'TYPE <table type>' for a table type.")] FunctionParameterInput[]? tables = null,
        [Description("Classic exception names, e.g. ['NOT_FOUND'].")] string[]? exceptions = null) =>
        Guard(() => _writer.PutFunctionModuleAsync(
            new FunctionModuleDefinition(
                name,
                functionGroup,
                shortText,
                remoteEnabled,
                Map(importing),
                Map(exporting),
                Map(changing),
                Map(tables),
                exceptions ?? [],
                source),
            cancellationToken));

    [McpServerTool(Name = "sap_delete_object", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Deletes a repository object. " + Scope +
        "Deleting a function group deletes all its function modules. Transparent tables can be deleted only if they are customer objects in a local package. " +
        "Ask the user before deleting anything you did not create in this session.")]
    public Task<RepositoryWriteResult> SapDeleteObject(
        [Description("One of: program, include, function_module, function_group, domain, data_element, table, structure, table_type.")] string objectType,
        [Description("Object name.")] string name,
        CancellationToken cancellationToken) =>
        Guard(() => _writer.DeleteObjectAsync(objectType, name, cancellationToken));

    [McpServerTool(Name = "sap_put_domain", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Creates or changes a domain and activates it. " + Scope + "Compare with sap_get_domain before changing an existing domain: the given definition replaces it completely, including fixed values.")]
    public Task<RepositoryWriteResult> SapPutDomain(
        [Description("Domain name.")] string name,
        [Description("Short description, at most 60 characters.")] string description,
        [Description("Dictionary data type: CHAR, NUMC, DATS, TIMS, DEC, CURR, QUAN, INT1, INT2, INT4, INT8, FLTP, CUKY, UNIT, LANG, CLNT, ACCP, RAW, SSTR, STRG.")] string dataType,
        CancellationToken cancellationToken,
        [Description("Number of characters/digits. Fixed-length types (DATS, TIMS, INT4, ...) may pass 0.")] int length = 0,
        [Description("Decimal places (DEC, CURR, QUAN, FLTP).")] int decimals = 0,
        [Description("Output length. Default derived from type and length.")] int? outputLength = null,
        [Description("Allow lower-case values.")] bool lowercase = false,
        [Description("Fixed values in order.")] DomainFixedValueInput[]? fixedValues = null,
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.PutDomainAsync(
            new DomainDefinition(
                name,
                description,
                dataType,
                length,
                decimals,
                outputLength,
                lowercase,
                (fixedValues ?? []).Select(value => new DomainFixedValue(value.Value, NullIfBlank(value.HighValue), NullIfBlank(value.Text))).ToList(),
                package),
            cancellationToken));

    [McpServerTool(Name = "sap_put_data_element", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Creates or changes a data element based on a domain and activates it. " + Scope + "The domain must exist and be active (sap_put_domain or sap_get_domain).")]
    public Task<RepositoryWriteResult> SapPutDataElement(
        [Description("Data element name.")] string name,
        [Description("Short description, at most 60 characters.")] string description,
        [Description("Domain name.")] string domain,
        [Description("Short field label, at most 10 characters.")] string shortLabel,
        [Description("Medium field label, at most 20 characters.")] string mediumLabel,
        [Description("Long field label, at most 40 characters.")] string longLabel,
        [Description("Column heading, at most 55 characters.")] string headingLabel,
        CancellationToken cancellationToken,
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.PutDataElementAsync(
            new DataElementDefinition(name, description, domain, shortLabel, mediumLabel, longLabel, headingLabel, package),
            cancellationToken));

    [McpServerTool(Name = "sap_put_structure", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Creates or changes an ABAP Dictionary STRUCTURE (TABCLASS INTTAB) whose components are typed with data elements, and activates it. " + Scope +
        "Only structures are supported: transparent database tables cannot be created or changed with this server. The field list replaces the existing one completely.")]
    public Task<RepositoryWriteResult> SapPutStructure(
        [Description("Structure name.")] string name,
        [Description("Short description, at most 60 characters.")] string description,
        [Description("Components in order.")] StructureFieldInput[] fields,
        CancellationToken cancellationToken,
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.PutStructureAsync(
            new StructureDefinition(
                name,
                description,
                (fields ?? []).Select(field => new StructureFieldDefinition(field.Name, field.DataElement)).ToList(),
                package),
            cancellationToken));

    [McpServerTool(Name = "sap_put_table", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description(
        "Creates a transparent database table whose fields are typed with data elements, and activates it (this creates the table in the database). " + Scope +
        "On an existing table it can ONLY append new non-key fields: send all current fields unchanged and in order (sap_get_table), followed by the new ones. " +
        "Removing, renaming, retyping, or reordering fields and key changes are refused; do those in SAP GUI (SE11/SE14).")]
    public Task<RepositoryWriteResult> SapPutTable(
        [Description("Table name, at most 16 characters.")] string name,
        [Description("Short description, at most 60 characters.")] string description,
        [Description("Fields in order, key fields first. For a client-dependent table the first field is MANDT (data element MANDT, key).")] TableFieldInput[] fields,
        CancellationToken cancellationToken,
        [Description("Delivery class: A (application data, default), C (customizing), L (temporary data).")] string deliveryClass = "A",
        [Description("Data class (technical settings), default 'APPL0' (master data); 'APPL1' transaction data, 'APPL2' customizing.")] string dataClass = "APPL0",
        [Description("Size category 0-9 (technical settings), default '0'.")] string sizeCategory = "0",
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.PutTableAsync(
            new TableDefinition(
                name,
                description,
                (fields ?? []).Select(field => new TableFieldDefinition(
                    field.Name, field.DataElement, field.Key, NullIfBlank(field.ReferenceTable), NullIfBlank(field.ReferenceField))).ToList(),
                deliveryClass,
                dataClass,
                sizeCategory,
                package),
            cancellationToken));

    [McpServerTool(Name = "sap_put_table_type", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Creates or changes a table type (standard table with default key) whose row type is a Dictionary structure, and activates it. " + Scope)]
    public Task<RepositoryWriteResult> SapPutTableType(
        [Description("Table type name.")] string name,
        [Description("Short description, at most 60 characters.")] string description,
        [Description("Row type: an active Dictionary structure.")] string rowType,
        CancellationToken cancellationToken,
        [Description("Local package, default '$TMP'.")] string package = "$TMP") =>
        Guard(() => _writer.PutTableTypeAsync(new TableTypeDefinition(name, description, rowType, package), cancellationToken));

    internal static IReadOnlyList<FunctionModuleParameterDefinition> Map(FunctionParameterInput[]? parameters) =>
        (parameters ?? [])
            .Select(parameter => new FunctionModuleParameterDefinition(
                parameter.Name,
                parameter.Type,
                parameter.Optional,
                NullIfBlank(parameter.DefaultValue),
                parameter.ByValue,
                NullIfBlank(parameter.Description)))
            .ToList();

    /// <summary>
    /// Turns writer refusals into tool errors (<see cref="McpException"/>, which the
    /// request filter reports as an isError result). "Not found" gets a search hint.
    /// </summary>
    internal static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (RepositoryWriteException ex) when (ex.IsNotFound)
        {
            throw new McpException($"{ex.Message} Use sap_list_repository_objects or sap_list_function_modules to search for the right name.", ex);
        }
        catch (RepositoryWriteException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}

public sealed record FunctionParameterInput(
    [property: Description("Parameter name, e.g. 'IV_MATNR'.")] string Name,
    [property: Description("Type: a Dictionary type name ('MATNR', 'BAPIRET2_T', 'STRING'), 'LIKE <table-field>', or for TABLES 'STRUCTURE <structure>'.")] string Type,
    [property: Description("Optional parameter (IMPORTING/CHANGING/TABLES).")] bool Optional = false,
    [property: Description("Default value as ABAP literal, e.g. \"'X'\" or 'SPACE' (IMPORTING/CHANGING only; implies optional).")] string? DefaultValue = null,
    [property: Description("Pass by value (default true). Remote-enabled modules require true. Ignored for TABLES.")] bool ByValue = true,
    [property: Description("Optional short description of the parameter.")] string? Description = null);

public sealed record DomainFixedValueInput(
    [property: Description("Fixed value (or lower bound of an interval), at most 10 characters.")] string Value,
    [property: Description("Optional upper bound of an interval.")] string? HighValue = null,
    [property: Description("Short text of the value, at most 60 characters.")] string? Text = null);

public sealed record TableFieldInput(
    [property: Description("Field name, at most 16 characters.")] string Name,
    [property: Description("Data element that types the field.")] string DataElement,
    [property: Description("True for key fields. Key fields must come first.")] bool Key = false,
    [property: Description("Only for currency (CURR) and quantity (QUAN) fields: table holding the currency/unit field, usually this table.")] string? ReferenceTable = null,
    [property: Description("Only for currency (CURR) and quantity (QUAN) fields: name of the currency (CUKY) or unit (UNIT) field.")] string? ReferenceField = null);

public sealed record StructureFieldInput(
    [property: Description("Component name.")] string Name,
    [property: Description("Data element that types the component.")] string DataElement);
