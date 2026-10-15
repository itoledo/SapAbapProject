using SapAbapProject.Core.Models;
using SapNwRfc;
using SapNwRfc.Exceptions;

namespace SapAbapProject.RfcExtractor.Extractors;

internal sealed class FunctionModuleExtractor : BaseExtractor
{
    public FunctionModuleExtractor(SapConnection connection, IReadOnlyList<string>? descriptionLanguages = null)
        : base(connection, descriptionLanguages) { }

    public override AbapObjectType ObjectType => AbapObjectType.FunctionModule;

    public override async Task<IReadOnlyList<AbapObject>> ExtractAsync(
        ImportOptions options,
        CancellationToken cancellationToken = default)
    {
        var functionNames = await Task.Run(() => SearchFunctionModules(options), cancellationToken);
        var results = new List<AbapObject>();

        foreach (var funcName in functionNames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var abapObject = await Task.Run(() => ExtractFunctionModule(funcName, options.IncludeSignature), cancellationToken);
                if (abapObject is not null)
                    results.Add(abapObject);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Debug.WriteLine($"Error extracting {funcName}: {ex.Message}");
            }
        }

        return results;
    }

    /// <summary>Extracts a single function module by name.</summary>
    internal Task<AbapObject?> ExtractByNameAsync(string functionName, CancellationToken cancellationToken = default) =>
        Task.Run(() => ExtractFunctionModule(functionName, includeSignature: true), cancellationToken);

    /// <summary>
    /// Lists function modules matching the given criteria. Returns lightweight summaries
    /// without source code — use <see cref="ExtractByNameAsync"/> to fetch full source.
    /// </summary>
    internal Task<IReadOnlyList<AbapObjectSummary>> ListAsync(
        string? namePattern,
        string? packageFilter,
        string? functionGroupFilter,
        int maxRows,
        bool remoteOnly,
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AbapObjectSummary>>(() =>
        {
            // A fixed number of round trips regardless of the result size:
            // names (TFDIR), packages (TADIR), and texts (TFTIT) are each read in batches.
            var conditions = new List<string>();
            if (!string.IsNullOrEmpty(namePattern))
                conditions.Add($"FUNCNAME LIKE '{SapRfcQuery.LikePattern(namePattern!)}'");
            if (!string.IsNullOrEmpty(functionGroupFilter))
                conditions.Add($"PNAME = 'SAPL{SapRfcQuery.Literal(functionGroupFilter!)}'");
            if (remoteOnly)
                conditions.Add("FMODE = 'R'");
            var where = conditions.Count > 0 ? string.Join(" AND ", conditions) : null;

            IReadOnlyList<Dictionary<string, string>> rows;
            var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(packageFilter))
            {
                // Resolve the package's function groups first, so maxRows applies
                // to modules of that package instead of to all modules.
                var package = packageFilter!.Trim().ToUpperInvariant();
                var groups = ReadTable("TADIR", ["OBJ_NAME"],
                        $"PGMID = 'R3TR' AND OBJECT = 'FUGR' AND DEVCLASS = '{SapRfcQuery.Literal(package)}'")
                    .Select(row => row["OBJ_NAME"].Trim())
                    .Where(group => group.Length > 0)
                    .ToList();
                foreach (var group in groups)
                    packages[group] = package;
                rows = ReadTableIn("TFDIR", ["FUNCNAME", "PNAME"], "PNAME", groups.Select(group => $"SAPL{group}"), where)
                    .OrderBy(row => row["FUNCNAME"].Trim(), StringComparer.Ordinal)
                    .Take(maxRows)
                    .ToList();
            }
            else
            {
                rows = ReadTable("TFDIR", ["FUNCNAME", "PNAME"], where, maxRows);
            }

            var entries = rows
                .Select(row =>
                {
                    var pname = row.GetValueOrDefault("PNAME", "").Trim();
                    return (Name: row["FUNCNAME"].Trim(),
                            Group: pname.StartsWith("SAPL", StringComparison.OrdinalIgnoreCase) ? pname.Substring(4) : null);
                })
                .Where(entry => entry.Name.Length > 0)
                .ToList();

            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(packageFilter))
            {
                var groups = entries.Where(entry => entry.Group is not null).Select(entry => entry.Group!);
                foreach (var row in ReadTableIn("TADIR", ["OBJ_NAME", "DEVCLASS"], "OBJ_NAME", groups,
                    "PGMID = 'R3TR' AND OBJECT = 'FUGR'"))
                {
                    packages[row["OBJ_NAME"].Trim()] = row.GetValueOrDefault("DEVCLASS", "").Trim();
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var descriptions = ReadTextsInLanguages("TFTIT", "FUNCNAME", "STEXT", "SPRAS", entries.Select(entry => entry.Name));

            return entries
                .Select(entry => new AbapObjectSummary(
                    entry.Name,
                    AbapObjectType.FunctionModule,
                    entry.Group is not null && packages.TryGetValue(entry.Group, out var package) && package.Length > 0 ? package : null,
                    entry.Group,
                    descriptions.TryGetValue(entry.Name, out var description) ? description : null))
                .ToList();
        }, cancellationToken);

    private IReadOnlyList<string> SearchFunctionModules(ImportOptions options)
    {
        var results = new List<string>();

        if (!string.IsNullOrEmpty(options.FunctionModuleNamePattern))
        {
            var pattern = options.FunctionModuleNamePattern!.Replace('*', '%');
            var where = $"FUNCNAME LIKE '{pattern}'";

            if (!string.IsNullOrEmpty(options.FunctionGroupFilter))
                where += $" AND PNAME = 'SAPL{options.FunctionGroupFilter}'";

            var funcs = ReadTable("TFDIR", ["FUNCNAME"], where, maxRows: 1000);
            results.AddRange(funcs.Select(f => f["FUNCNAME"].Trim()));
        }

        if (options.Packages.Count > 0)
        {
            foreach (var package in options.Packages)
            {
                var fugrs = ReadTable("TADIR", ["OBJ_NAME"],
                    $"PGMID = 'R3TR' AND OBJECT = 'FUGR' AND DEVCLASS = '{package}'");
                foreach (var fugr in fugrs)
                {
                    var area = fugr["OBJ_NAME"].Trim();
                    var funcs = ReadTable("TFDIR", ["FUNCNAME"], $"PNAME = 'SAPL{area}'");
                    results.AddRange(funcs.Select(f => f["FUNCNAME"].Trim()));
                }
            }
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private AbapObject? ExtractFunctionModule(string functionName, bool includeSignature)
    {
        var tfdir = ReadTable("TFDIR", ["PNAME", "INCLUDE"], $"FUNCNAME = '{SapRfcQuery.Literal(functionName)}'", 1);
        if (tfdir.Count == 0)
            return null;

        var pname = tfdir[0].GetValueOrDefault("PNAME", "").Trim();
        var includeSuffix = tfdir[0].GetValueOrDefault("INCLUDE", "").Trim();
        var funcGroup = pname.StartsWith("SAPL", StringComparison.OrdinalIgnoreCase) ? pname.Substring(4) : null;

        // One RPY_FUNCTIONMODULE_READ_NEW call returns source (any line length)
        // and interface. Fallbacks: RPY_FUNCTIONMODULE_READ (source only, lines
        // <= 72 chars), then the L<AREA>U<NN> include; RFC_GET_FUNCTION_INTERFACE
        // for the signature.
        var rpy = ReadViaRpy(functionName);
        var source = rpy?.Source
                  ?? GetSourceViaRpyClassic(functionName)
                  ?? GetSourceViaInclude(pname, includeSuffix)
                  ?? "";
        var signature = rpy?.Signature
                     ?? GetInterfaceViaRfc(functionName)
                     ?? [];

        string? packageName = null;
        string? description = null;

        try
        {
            if (funcGroup is not null)
            {
                var devclass = ReadTable("TADIR", ["DEVCLASS"],
                    $"PGMID = 'R3TR' AND OBJECT = 'FUGR' AND OBJ_NAME = '{SapRfcQuery.Literal(funcGroup)}'");
                if (devclass.Count > 0)
                    packageName = devclass[0]["DEVCLASS"].Trim();
            }

            var tftit = ReadTableInLanguages("TFTIT", ["STEXT"], $"FUNCNAME = '{SapRfcQuery.Literal(functionName)}'", "SPRAS");
            if (tftit.Count > 0)
                description = tftit[0]["STEXT"].Trim();
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            // Package and description are non-critical metadata.
        }

        var header = BuildHeader(functionName, funcGroup, packageName, description, signature, includeSignature);

        var metadata = new FunctionModuleMetadata(
            signature.Select(p => new FunctionParameter(
                Kind: ExpandParameterKind(p.Kind),
                Name: p.Name,
                TypeRef: p.TypeRef,
                DefaultValue: string.IsNullOrWhiteSpace(p.DefaultValue) ? null : p.DefaultValue,
                Optional: !string.IsNullOrWhiteSpace(p.Optional) && p.Optional.Trim() == "X"
            )).ToList());

        return new AbapObject
        {
            Name = functionName,
            ObjectType = AbapObjectType.FunctionModule,
            PackageName = packageName,
            FunctionGroup = funcGroup,
            Description = description,
            SourceCode = header + source,
            Metadata = metadata,
        };
    }

    private static string ExpandParameterKind(string kind) => kind switch
    {
        "I" => "IMPORTING",
        "E" => "EXPORTING",
        "C" => "CHANGING",
        "T" => "TABLES",
        _ => kind,
    };

    /// <summary>
    /// RPY_FUNCTIONMODULE_READ_NEW (used by SE37) returns the source in NEW_SOURCE
    /// (STRING_TABLE, read via <see cref="SapRfcStringTableReader"/>) when lines are
    /// longer than 72 characters and in SOURCE otherwise, plus the parameter tables.
    /// Parts that come back empty are null so the caller can fall back per part.
    /// Application errors return null; a lost connection propagates.
    /// </summary>
    private (string? Source, FuncParam[]? Signature)? ReadViaRpy(string functionName)
    {
        try
        {
            using var func = Connection.CreateFunction("RPY_FUNCTIONMODULE_READ_NEW");
            var output = func.Invoke<RpyFuncReadOutput>(
                new RpyFuncReadInput { FunctionName = functionName });

            var longLines = SapRfcStringTableReader.ReadStringTable(func, "NEW_SOURCE");
            var classicLines = output.Source ?? [];
            var source = longLines is { Count: > 0 }
                ? string.Join(Environment.NewLine, longLines)
                : classicLines.Length > 0
                    ? string.Join(Environment.NewLine, classicLines.Select(l => l.Line))
                    : null;

            var all = new List<FuncParam>();
            foreach (var p in output.ImportParams ?? [])
                all.Add(new FuncParam("I", p.Parameter.Trim(), TypeOf(p.Type, p.DbField), p.DefaultValue.Trim(), p.Optional.Trim()));
            foreach (var p in output.ExportParams ?? [])
                all.Add(new FuncParam("E", p.Parameter.Trim(), TypeOf(p.Type, p.DbField), "", ""));
            foreach (var p in output.ChangingParams ?? [])
                all.Add(new FuncParam("C", p.Parameter.Trim(), TypeOf(p.Type, p.DbField), p.DefaultValue.Trim(), p.Optional.Trim()));
            foreach (var p in output.TableParams ?? [])
                all.Add(new FuncParam("T", p.Parameter.Trim(), TypeOf(p.Type, p.DbStruct), "", p.Optional.Trim()));

            return (source, all.Count > 0 ? all.ToArray() : null);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return null;
        }

        static string TypeOf(string type, string dictionaryReference) =>
            string.IsNullOrWhiteSpace(type) ? dictionaryReference.Trim() : type.Trim();
    }

    /// <summary>
    /// Fallback: RPY_FUNCTIONMODULE_READ, which only works for source lines of
    /// up to 72 characters (message FL 180 otherwise).
    /// </summary>
    private string? GetSourceViaRpyClassic(string functionName)
    {
        try
        {
            using var func = Connection.CreateFunction("RPY_FUNCTIONMODULE_READ");
            var output = func.Invoke<RpySourceOnlyOutput>(new RpyFuncReadInput { FunctionName = functionName });
            var lines = output.Source ?? [];
            if (lines.Length > 0)
                return string.Join(Environment.NewLine, lines.Select(l => l.Line));
        }
        catch (Exception ex) when (IsRecoverable(ex)) { }
        return null;
    }

    /// <summary>
    /// Fallback: read the function module include. TFDIR.INCLUDE stores a
    /// numeric suffix (e.g. "11"); the include program is L&lt;AREA&gt;U&lt;NN&gt;
    /// where AREA = PNAME minus the "SAPL" prefix.
    /// </summary>
    private string? GetSourceViaInclude(string pname, string includeSuffix)
    {
        if (string.IsNullOrEmpty(pname))
            return null;

        // Derive function group area from pool name (SAPLZSW_APP → ZSW_APP)
        var area = pname.StartsWith("SAPL", StringComparison.OrdinalIgnoreCase)
            ? pname.Substring(4)
            : pname;
        var includeName = $"L{area}U{(string.IsNullOrEmpty(includeSuffix) ? "01" : includeSuffix)}";

        try
        {
            var lines = ReadProgramSource(includeName);
            return lines is { Count: > 0 } ? string.Join(Environment.NewLine, lines) : null;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Fallback: RFC_GET_FUNCTION_INTERFACE.
    /// </summary>
    private FuncParam[]? GetInterfaceViaRfc(string functionName)
    {
        try
        {
            using var ifFunc = Connection.CreateFunction("RFC_GET_FUNCTION_INTERFACE");
            var ifOutput = ifFunc.Invoke<FuncInterfaceOutput>(
                new ReadFuncModuleInput { FuncName = functionName });
            var raw = ifOutput.Params ?? [];
            if (raw.Length > 0)
                return raw.Select(r => new FuncParam(
                    r.ParamKind.Trim(), r.Parameter.Trim(),
                    $"{r.TabName.Trim()} {r.FieldName.Trim()}".Trim(),
                    r.Default.Trim(), r.Optional.Trim())).ToArray();
        }
        catch (Exception ex) when (IsRecoverable(ex)) { }
        return null;
    }

    private static string BuildHeader(
        string name,
        string? funcGroup,
        string? packageName,
        string? description,
        FuncParam[] signature,
        bool includeSignature)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("*----------------------------------------------------------------------*");
        sb.AppendLine($"* Function Module: {name}");
        if (funcGroup is not null)
            sb.AppendLine($"* Function Group:  {funcGroup}");
        if (packageName is not null)
            sb.AppendLine($"* Package:         {packageName}");
        if (description is not null)
            sb.AppendLine($"* Description:     {description}");
        sb.AppendLine($"* Extracted:       {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        if (includeSignature && signature.Length > 0)
        {
            sb.AppendLine("*----------------------------------------------------------------------*");
            foreach (var kind in new[] { ("I", "IMPORTING"), ("E", "EXPORTING"), ("C", "CHANGING"), ("T", "TABLES") })
            {
                var group = signature.Where(s => s.Kind == kind.Item1).ToArray();
                if (group.Length > 0)
                {
                    sb.AppendLine($"* {kind.Item2}");
                    foreach (var p in group)
                        sb.AppendLine($"*   {p.Name,-30} TYPE {p.TypeRef}".TrimEnd());
                }
            }
        }

        sb.AppendLine("*----------------------------------------------------------------------*");
        return sb.ToString();
    }
}

// Unified parameter info
internal sealed record FuncParam(string Kind, string Name, string TypeRef, string DefaultValue, string Optional);

// RPY_FUNCTIONMODULE_READ models
internal sealed class RpyFuncReadInput
{
    [SapName("FUNCTIONNAME")]
    public string FunctionName { get; set; } = string.Empty;
}

internal sealed class RpyFuncReadOutput
{
    [SapName("SOURCE")]
    public SourceLine[] Source { get; set; } = [];

    [SapName("IMPORT_PARAMETER")]
    public RpyImportParam[] ImportParams { get; set; } = [];

    [SapName("EXPORT_PARAMETER")]
    public RpyExportParam[] ExportParams { get; set; } = [];

    [SapName("CHANGING_PARAMETER")]
    public RpyImportParam[] ChangingParams { get; set; } = [];

    [SapName("TABLES_PARAMETER")]
    public RpyTableParam[] TableParams { get; set; } = [];
}

internal sealed class RpySourceOnlyOutput
{
    [SapName("SOURCE")]
    public SourceLine[] Source { get; set; } = [];
}

// RSIMP / RSCHA rows. REFERENCE is the pass-by-reference flag, not the type:
// the type is in TYP (TYPE) or DBFIELD (LIKE).
internal sealed class RpyImportParam
{
    [SapName("PARAMETER")]
    public string Parameter { get; set; } = string.Empty;

    [SapName("TYP")]
    public string Type { get; set; } = string.Empty;

    [SapName("DBFIELD")]
    public string DbField { get; set; } = string.Empty;

    [SapName("DEFAULT")]
    public string DefaultValue { get; set; } = string.Empty;

    [SapName("OPTIONAL")]
    public string Optional { get; set; } = string.Empty;
}

// RSEXP rows
internal sealed class RpyExportParam
{
    [SapName("PARAMETER")]
    public string Parameter { get; set; } = string.Empty;

    [SapName("TYP")]
    public string Type { get; set; } = string.Empty;

    [SapName("DBFIELD")]
    public string DbField { get; set; } = string.Empty;
}

// RSTBL rows
internal sealed class RpyTableParam
{
    [SapName("PARAMETER")]
    public string Parameter { get; set; } = string.Empty;

    [SapName("TYP")]
    public string Type { get; set; } = string.Empty;

    [SapName("DBSTRUCT")]
    public string DbStruct { get; set; } = string.Empty;

    [SapName("OPTIONAL")]
    public string Optional { get; set; } = string.Empty;
}

// RFC_READ_REPORT models
internal sealed class ReadReportInput
{
    [SapName("PROGRAM")]
    public string ProgramName { get; set; } = string.Empty;
}

internal sealed class ReadReportOutput
{
    [SapName("REPORT_TAB")]
    public SourceLine[] Source { get; set; } = [];
}

// RFC_GET_FUNCTION_INTERFACE models (fallback)
internal sealed class FuncInterfaceOutput
{
    [SapName("PARAMS")]
    public FuncInterfaceParam[] Params { get; set; } = [];
}

internal sealed class ReadFuncModuleInput
{
    [SapName("FUNCNAME")]
    public string FuncName { get; set; } = string.Empty;
}

internal sealed class SourceLine
{
    [SapName("LINE")]
    public string Line { get; set; } = string.Empty;
}

internal sealed class FuncInterfaceParam
{
    [SapName("PARAMCLASS")]
    public string ParamKind { get; set; } = string.Empty;

    [SapName("PARAMETER")]
    public string Parameter { get; set; } = string.Empty;

    [SapName("TABNAME")]
    public string TabName { get; set; } = string.Empty;

    [SapName("FIELDNAME")]
    public string FieldName { get; set; } = string.Empty;

    [SapName("EXID")]
    public string Exid { get; set; } = string.Empty;

    [SapName("OPTIONAL")]
    public string Optional { get; set; } = string.Empty;

    [SapName("DEFAULT")]
    public string Default { get; set; } = string.Empty;
}
