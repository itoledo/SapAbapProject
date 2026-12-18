using System.Text.RegularExpressions;
using SapAbapProject.Core.Models;

namespace SapAbapProject.RfcExtractor.Writing;

/// <summary>
/// Pure validation and normalization for repository writes. Everything here runs
/// before SAP is called, so a bad request never reaches a function that could
/// open a dialog (which over RFC short-dumps with DYNPRO_SEND_IN_BACKGROUND).
/// </summary>
internal static class RepositoryWriteRules
{
    /// <summary>Line length of ABAPSOURCE / RSSOURCE tables (syntax check, function module insert).</summary>
    public const int ShortLineLength = 72;

    /// <summary>Line length of ABAPTXT255 tables (SOURCE_EXTENDED of RPY_PROGRAM_INSERT / RPY_INCLUDE_UPDATE).</summary>
    public const int ExtendedLineLength = 255;

    public const string DefaultPackage = "$TMP";
    public const string HelperFunctionGroup = "ZMCP_HELPERS";

    public const int ProgramNameMaxLength = 30;
    public const int IncludeNameMaxLength = 40;
    public const int FunctionGroupNameMaxLength = 26;
    public const int FunctionModuleNameMaxLength = 30;
    public const int DictionaryNameMaxLength = 30;
    public const int TitleMaxLength = 70;
    public const int ShortTextMaxLength = 74;
    public const int DdicTextMaxLength = 60;

    private static readonly Regex FunctionStatement =
        new(@"^\s*FUNCTION\s+([A-Za-z0-9_/]+)\s*\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex EndFunctionStatement =
        new(@"^\s*ENDFUNCTION\s*\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ---------------------------------------------------------------- names

    /// <summary>
    /// Normalizes a customer object name: upper case, starts with Z or Y, letters,
    /// digits, and underscores only (namespaces are not supported), bounded length.
    /// </summary>
    public static string CustomerName(string? name, string what, int maxLength)
    {
        var normalized = (name ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0)
            throw new ArgumentException($"{what} name is required.");
        if (normalized[0] != 'Z' && normalized[0] != 'Y')
            throw new ArgumentException(
                $"{what} '{normalized}' is not a customer object. This server only creates, changes, or deletes objects whose name starts with Z or Y.");
        if (normalized.Length > maxLength)
            throw new ArgumentException($"{what} name '{normalized}' is longer than {maxLength} characters.");
        foreach (var character in normalized)
        {
            if (!IsAsciiLetterOrDigit(character) && character != '_')
                throw new ArgumentException(
                    $"{what} name '{normalized}' may only contain letters, digits, and underscores (namespaces such as /ABC/ are not supported).");
        }

        return normalized;
    }

    /// <summary>
    /// Normalizes an include name. Customer includes start with Z/Y; function group
    /// includes are <c>L&lt;group&gt;&lt;3-character suffix&gt;</c> (e.g. LZFOOTOP, LZFOOU01)
    /// and belong to a Z/Y function group, which is returned.
    /// </summary>
    public static (string Name, string? FunctionGroup) IncludeName(string? name)
    {
        var normalized = (name ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length > 4 && normalized[0] == 'L' && (normalized[1] == 'Z' || normalized[1] == 'Y'))
        {
            var group = CustomerName(normalized.Substring(1, normalized.Length - 4), "Function group", FunctionGroupNameMaxLength);
            CustomerName("Z" + normalized.Substring(normalized.Length - 3), "Include suffix", 4);
            return (normalized, group);
        }

        return (CustomerName(normalized, "Include", IncludeNameMaxLength), null);
    }

    /// <summary>Normalizes a local package: blank means $TMP; anything else must start with $.</summary>
    public static string LocalPackage(string? package)
    {
        var normalized = string.IsNullOrWhiteSpace(package) ? DefaultPackage : package!.Trim().ToUpperInvariant();
        if (normalized[0] != '$')
            throw new ArgumentException(
                $"Package '{normalized}' is not a local package. This server only writes to local packages (name starting with $, default $TMP); transportable packages need a transport request, which is not supported.");
        if (normalized.Length > 30)
            throw new ArgumentException($"Package name '{normalized}' is longer than 30 characters.");
        foreach (var character in normalized.Substring(1))
        {
            if (!IsAsciiLetterOrDigit(character) && character != '_')
                throw new ArgumentException($"Package name '{normalized}' contains unsupported characters.");
        }

        return normalized;
    }

    public static bool IsLocalPackage(string? package) =>
        !string.IsNullOrEmpty(package) && package!.Trim().StartsWith("$", StringComparison.Ordinal);

    /// <summary>A plain ABAP identifier such as a parameter, exception, or field name.</summary>
    public static string Identifier(string? name, string what, int maxLength = 30)
    {
        var normalized = (name ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0)
            throw new ArgumentException($"{what} name is required.");
        if (normalized.Length > maxLength)
            throw new ArgumentException($"{what} name '{normalized}' is longer than {maxLength} characters.");
        if (!IsAsciiLetter(normalized[0]))
            throw new ArgumentException($"{what} name '{normalized}' must start with a letter.");
        foreach (var character in normalized)
        {
            if (!IsAsciiLetterOrDigit(character) && character != '_')
                throw new ArgumentException($"{what} name '{normalized}' may only contain letters, digits, and underscores.");
        }

        return normalized;
    }

    /// <summary>A Dictionary type reference such as BAPIRET2, MARA-MATNR, or /ABC/TYPE.</summary>
    public static string TypeName(string? name, string what, int maxLength)
    {
        var normalized = (name ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0)
            throw new ArgumentException($"{what} is required.");
        if (normalized.Length > maxLength)
            throw new ArgumentException($"{what} '{normalized}' is longer than {maxLength} characters.");
        foreach (var character in normalized)
        {
            if (!IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '/'))
                throw new ArgumentException(
                    $"{what} '{normalized}' is not a single Dictionary type name (only letters, digits, _, -, and / are allowed).");
        }

        return normalized;
    }

    public static string Text(string? value, string what, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
            throw new ArgumentException($"{what} is required.");
        if (text.Length > maxLength)
            throw new ArgumentException($"{what} is longer than {maxLength} characters ({text.Length}).");
        return text;
    }

    /// <summary>Refuses objects of the ZMCP_HELPERS group this server depends on.</summary>
    public static void EnsureNotHelperProgram(string programName)
    {
        if (programName.StartsWith(HelperFunctionGroup, StringComparison.Ordinal) ||
            programName.StartsWith("L" + HelperFunctionGroup, StringComparison.Ordinal) ||
            programName.StartsWith("SAPL" + HelperFunctionGroup, StringComparison.Ordinal))
        {
            throw HelperGroupProtected(programName);
        }
    }

    public static void EnsureNotHelperGroup(string? functionGroup, string objectName)
    {
        if (string.Equals(functionGroup, HelperFunctionGroup, StringComparison.OrdinalIgnoreCase))
            throw HelperGroupProtected(objectName);
    }

    private static ArgumentException HelperGroupProtected(string name) =>
        new($"'{name}' belongs to the {HelperFunctionGroup} function group that this server uses for writes; it cannot be changed with these tools. Change it in SAP GUI (see abap/ZMCP_HELPERS/README.md).");

    // ---------------------------------------------------------------- source

    /// <summary>
    /// Splits source text into lines (CRLF, LF, or CR), trims trailing blanks, and
    /// drops the empty element produced by a final line break.
    /// </summary>
    public static List<string> SplitSource(string? source)
    {
        var normalized = (source ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').Select(line => line.TrimEnd(' ')).ToList();
        if (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>
    /// Rejects lines longer than <paramref name="maxLength"/> and tab characters.
    /// Lines are never truncated: a truncated statement would silently change the program.
    /// </summary>
    public static void ValidateLines(IReadOnlyList<string> lines, int maxLength, string context)
    {
        var tooLong = new List<int>();
        var withTabs = new List<int>();
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Length > maxLength)
                tooLong.Add(index + 1);
            if (lines[index].IndexOf('\t') >= 0)
                withTabs.Add(index + 1);
        }

        if (tooLong.Count > 0)
        {
            throw new ArgumentException(
                $"{context}: line(s) {FormatLineNumbers(tooLong)} are longer than {maxLength} characters. " +
                "Lines are never truncated; break long statements over several lines.");
        }

        if (withTabs.Count > 0)
        {
            throw new ArgumentException(
                $"{context}: line(s) {FormatLineNumbers(withTabs)} contain tab characters. Use spaces for indentation.");
        }
    }

    public static bool AllLinesFit(IReadOnlyList<string> lines, int maxLength) =>
        lines.All(line => line.Length <= maxLength);

    private static string FormatLineNumbers(IReadOnlyList<int> numbers) =>
        numbers.Count <= 10
            ? string.Join(", ", numbers)
            : string.Join(", ", numbers.Take(10)) + $" (and {numbers.Count - 10} more)";

    /// <summary>
    /// Returns the body of a function module. Accepts either the body alone or the
    /// complete include text (FUNCTION line, <c>*"</c> interface comment block,
    /// body, ENDFUNCTION), in which case the frame is removed.
    /// </summary>
    public static List<string> ExtractFunctionBody(IReadOnlyList<string> lines, string functionName)
    {
        var functionIndex = IndexOfFunctionStatement(lines);
        var endIndex = LastIndexOf(lines, EndFunctionStatement);

        if (functionIndex < 0)
        {
            if (endIndex >= 0)
                throw new ArgumentException("The source contains ENDFUNCTION but no FUNCTION statement. Pass only the body, or the complete FUNCTION ... ENDFUNCTION block.");
            return lines.ToList();
        }

        var declaredName = FunctionStatement.Match(lines[functionIndex]).Groups[1].Value.ToUpperInvariant();
        if (!string.Equals(declaredName, functionName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The source declares FUNCTION {declaredName}, but the target is {functionName}.");
        if (endIndex < functionIndex)
            throw new ArgumentException("The source contains a FUNCTION statement without a matching ENDFUNCTION.");
        if (lines.Skip(endIndex + 1).Any(line => !IsBlankOrComment(line)))
            throw new ArgumentException("The source contains statements after ENDFUNCTION.");
        if (lines.Take(functionIndex).Any(line => !IsBlankOrComment(line)))
            throw new ArgumentException("The source contains statements before the FUNCTION statement.");

        var bodyStart = functionIndex + 1;
        while (bodyStart < endIndex && lines[bodyStart].StartsWith("*\"", StringComparison.Ordinal))
            bodyStart++;

        return lines.Skip(bodyStart).Take(endIndex - bodyStart).ToList();
    }

    /// <summary>
    /// Rebuilds a function module include: keeps everything up to and including the
    /// FUNCTION line and its <c>*"</c> interface comment block, then the new body,
    /// then the existing ENDFUNCTION line and whatever follows it.
    /// </summary>
    public static FunctionIncludeSource RebuildFunctionInclude(
        IReadOnlyList<string> existingInclude,
        IReadOnlyList<string> body,
        string functionName)
    {
        var functionIndex = IndexOfFunctionStatement(existingInclude);
        var endIndex = LastIndexOf(existingInclude, EndFunctionStatement);
        if (functionIndex < 0 || endIndex < functionIndex)
        {
            throw new RepositoryWriteException(
                $"The stored include of function module {functionName} has no FUNCTION ... ENDFUNCTION frame, so it cannot be updated safely.");
        }

        var declaredName = FunctionStatement.Match(existingInclude[functionIndex]).Groups[1].Value;
        if (!string.Equals(declaredName, functionName, StringComparison.OrdinalIgnoreCase))
        {
            throw new RepositoryWriteException(
                $"The stored include declares FUNCTION {declaredName.ToUpperInvariant()}, not {functionName}; refusing to update it.");
        }

        var headerEnd = functionIndex + 1;
        while (headerEnd < endIndex && existingInclude[headerEnd].StartsWith("*\"", StringComparison.Ordinal))
            headerEnd++;

        var lines = new List<string>(existingInclude.Take(headerEnd));
        var bodyStartLine = lines.Count + 1;
        lines.AddRange(body);
        lines.AddRange(existingInclude.Skip(endIndex));
        return new FunctionIncludeSource(lines, bodyStartLine);
    }

    private static int IndexOfFunctionStatement(IReadOnlyList<string> lines)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            if (FunctionStatement.IsMatch(lines[index]))
                return index;
        }

        return -1;
    }

    private static int LastIndexOf(IReadOnlyList<string> lines, Regex pattern)
    {
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            if (pattern.IsMatch(lines[index]))
                return index;
        }

        return -1;
    }

    private static bool IsBlankOrComment(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length == 0 || line.StartsWith("*", StringComparison.Ordinal) || trimmed.StartsWith("\"", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- requests

    public static ProgramCreatePlan NormalizeProgramCreate(ProgramCreateRequest request)
    {
        var kind = (request.Kind ?? "report").Trim().ToLowerInvariant();
        string name;
        string programType;
        switch (kind)
        {
            case "report":
            case "program":
                name = CustomerName(request.Name, "Program", ProgramNameMaxLength);
                programType = "1";
                kind = "report";
                break;
            case "include":
                var include = IncludeName(request.Name);
                if (include.FunctionGroup is not null)
                    throw new ArgumentException($"'{include.Name}' is a function group include name. Function group includes are created by SAP with the function group or function module; use sap_update_source to change them.");
                name = include.Name;
                programType = "I";
                break;
            default:
                throw new ArgumentException("kind must be 'report' or 'include'.");
        }

        EnsureNotHelperProgram(name);
        var title = Text(request.Title, "Title", TitleMaxLength);
        var package = LocalPackage(request.Package);
        var lines = SplitSource(request.Source);
        if (lines.Count == 0)
            throw new ArgumentException("Source is required.");
        ValidateLines(lines, ExtendedLineLength, $"Source of {name}");
        return new ProgramCreatePlan(name, kind, programType, title, package, lines);
    }

    public static SourceUpdatePlan NormalizeSourceUpdate(SourceUpdateRequest request)
    {
        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        var lines = SplitSource(request.Source);
        if (lines.Count == 0)
            throw new ArgumentException("Source is required: sap_update_source replaces the complete source.");

        switch (kind)
        {
            case "program":
            case "report":
            {
                var name = CustomerName(request.Name, "Program", IncludeNameMaxLength);
                EnsureNotHelperProgram(name);
                ValidateLines(lines, ExtendedLineLength, $"Source of {name}");
                return new SourceUpdatePlan(name, "program", lines, request.Force, null, null);
            }
            case "include":
            {
                var include = IncludeName(request.Name);
                EnsureNotHelperProgram(include.Name);
                EnsureNotHelperGroup(include.FunctionGroup, include.Name);
                ValidateLines(lines, ExtendedLineLength, $"Source of {include.Name}");
                var mainProgram = string.IsNullOrWhiteSpace(request.MainProgram)
                    ? null
                    : SapRfcQuery.Identifier(request.MainProgram!, nameof(request.MainProgram));
                return new SourceUpdatePlan(include.Name, "include", lines, request.Force, mainProgram, include.FunctionGroup);
            }
            case "function_module":
            {
                var name = CustomerName(request.Name, "Function module", FunctionModuleNameMaxLength);
                var body = ExtractFunctionBody(lines, name);
                ValidateLines(body, ExtendedLineLength, $"Body of {name}");
                return new SourceUpdatePlan(name, "function_module", body, request.Force, null, null);
            }
            default:
                throw new ArgumentException("kind must be 'program', 'include', or 'function_module'.");
        }
    }

    public static FunctionGroupCreateRequest NormalizeFunctionGroupCreate(FunctionGroupCreateRequest request)
    {
        var name = CustomerName(request.Name, "Function group", FunctionGroupNameMaxLength);
        EnsureNotHelperGroup(name, name);
        return new FunctionGroupCreateRequest(
            name,
            Text(request.ShortText, "Short text", ShortTextMaxLength),
            LocalPackage(request.Package));
    }

    public static FunctionModulePlan NormalizeFunctionModule(FunctionModuleDefinition definition)
    {
        var name = CustomerName(definition.Name, "Function module", FunctionModuleNameMaxLength);
        var group = CustomerName(definition.FunctionGroup, "Function group", FunctionGroupNameMaxLength);
        EnsureNotHelperGroup(group, name);
        var shortText = Text(definition.ShortText, "Short text", ShortTextMaxLength);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var importing = NormalizeParameters(definition.Importing, "IMPORTING", definition.RemoteEnabled, seen);
        var exporting = NormalizeParameters(definition.Exporting, "EXPORTING", definition.RemoteEnabled, seen);
        var changing = NormalizeParameters(definition.Changing, "CHANGING", definition.RemoteEnabled, seen);
        var tables = NormalizeParameters(definition.Tables, "TABLES", definition.RemoteEnabled, seen);

        var exceptions = new List<string>();
        foreach (var exception in definition.Exceptions ?? [])
        {
            var exceptionName = Identifier(exception, "Exception");
            if (!seen.Add(exceptionName))
                throw new ArgumentException($"Name '{exceptionName}' is used more than once in the interface.");
            exceptions.Add(exceptionName);
        }

        var body = ExtractFunctionBody(SplitSource(definition.Source), name);
        ValidateLines(body, ShortLineLength, $"Body of {name} (RPY_FUNCTIONMODULE_INSERT accepts at most {ShortLineLength} characters per line)");

        var normalized = new FunctionModuleDefinition(
            name, group, shortText, definition.RemoteEnabled,
            importing, exporting, changing, tables, exceptions,
            string.Join("\n", body));
        return new FunctionModulePlan(normalized, body);
    }

    private static List<FunctionModuleParameterDefinition> NormalizeParameters(
        IReadOnlyList<FunctionModuleParameterDefinition>? parameters,
        string kind,
        bool remoteEnabled,
        ISet<string> seen)
    {
        var result = new List<FunctionModuleParameterDefinition>();
        foreach (var parameter in parameters ?? [])
        {
            var name = Identifier(parameter.Name, $"{kind} parameter");
            if (!seen.Add(name))
                throw new ArgumentException($"Name '{name}' is used more than once in the interface.");

            // Validates the TYPE / LIKE / STRUCTURE syntax early.
            _ = ParseParameterType(parameter.Type, kind == "TABLES", $"{kind} parameter {name}");

            var defaultValue = string.IsNullOrWhiteSpace(parameter.DefaultValue) ? null : parameter.DefaultValue!.Trim();
            if (defaultValue is not null)
            {
                if (kind is "EXPORTING" or "TABLES")
                    throw new ArgumentException($"{kind} parameter {name} cannot have a default value.");
                if (defaultValue.Length > 21)
                    throw new ArgumentException($"Default value of {name} is longer than 21 characters.");
            }

            if (kind == "EXPORTING" && parameter.Optional)
                throw new ArgumentException($"EXPORTING parameter {name} cannot be optional (exporting parameters are always optional for the caller).");

            if (remoteEnabled && !parameter.ByValue && kind != "TABLES")
            {
                throw new ArgumentException(
                    $"{kind} parameter {name} is passed by reference, but remote-enabled function modules must pass all IMPORTING, EXPORTING, and CHANGING parameters by value. Set byValue to true or remoteEnabled to false.");
            }

            var description = string.IsNullOrWhiteSpace(parameter.Description) ? null : parameter.Description!.Trim();
            if (description is not null && description.Length > 79)
                throw new ArgumentException($"Description of {name} is longer than 79 characters.");

            result.Add(parameter with
            {
                Name = name,
                Type = parameter.Type.Trim(),
                DefaultValue = defaultValue,
                Optional = parameter.Optional || defaultValue is not null,
                Description = description,
            });
        }

        return result;
    }

    /// <summary>
    /// Splits a parameter type into the RFC fields of RSIMP/RSEXP/RSCHA (TYP = TYPE,
    /// DBFIELD = LIKE) or RSTBL (TYP = TYPE, DBSTRUCT = STRUCTURE/LIKE). A bare name
    /// means TYPE, except for TABLES parameters where it means STRUCTURE.
    /// </summary>
    public static (string Typ, string Like) ParseParameterType(string? type, bool isTablesParameter, string what)
    {
        var text = Regex.Replace((type ?? string.Empty).Trim(), @"\s+", " ");
        if (text.Length == 0)
            throw new ArgumentException($"{what} needs a type.");

        var upper = text.ToUpperInvariant();
        if (upper.StartsWith("TYPE REF TO ", StringComparison.Ordinal) || upper.StartsWith("REF TO ", StringComparison.Ordinal))
            throw new ArgumentException($"{what}: TYPE REF TO parameters are not supported by this tool.");

        if (upper.StartsWith("LIKE ", StringComparison.Ordinal))
            return (string.Empty, TypeName(upper.Substring(5), $"{what} LIKE reference", 26));
        if (upper.StartsWith("STRUCTURE ", StringComparison.Ordinal))
        {
            if (!isTablesParameter)
                throw new ArgumentException($"{what}: STRUCTURE is only valid for TABLES parameters; use the type name or LIKE.");
            return (string.Empty, TypeName(upper.Substring(10), $"{what} STRUCTURE reference", 26));
        }

        if (upper.StartsWith("TYPE ", StringComparison.Ordinal))
            return (TypeName(upper.Substring(5), $"{what} type", 132), string.Empty);

        return isTablesParameter
            ? (string.Empty, TypeName(upper, $"{what} STRUCTURE reference", 26))
            : (TypeName(upper, $"{what} type", 132), string.Empty);
    }

    /// <summary>Maps a delete objectType to the helper call and TADIR object.</summary>
    public static DeleteTarget NormalizeDelete(string? objectType, string? name)
    {
        var kind = (objectType ?? string.Empty).Trim().ToLowerInvariant();
        switch (kind)
        {
            case "program":
            case "include":
            {
                var normalized = kind == "program"
                    ? CustomerName(name, "Program", IncludeNameMaxLength)
                    : IncludeName(name) is var include && include.FunctionGroup is null
                        ? include.Name
                        : throw new ArgumentException("Function group includes cannot be deleted on their own; delete the function module or the function group.");
                EnsureNotHelperProgram(normalized);
                return new DeleteTarget(kind, normalized, "PROG", "Z_MCP_DELETE_PROGRAM", "IV_PROGRAM", null, false);
            }
            case "function_module":
            {
                var normalized = CustomerName(name, "Function module", FunctionModuleNameMaxLength);
                return new DeleteTarget(kind, normalized, null, "Z_MCP_DELETE_FUNCTION", "IV_FUNCNAME", null, true);
            }
            case "function_group":
            {
                var normalized = CustomerName(name, "Function group", FunctionGroupNameMaxLength);
                EnsureNotHelperGroup(normalized, normalized);
                return new DeleteTarget(kind, normalized, "FUGR", "Z_MCP_DELETE_FUNCTION_GROUP", "IV_AREA", null, true);
            }
            case "domain":
                return DdicDelete(kind, name, "DOMA");
            case "data_element":
                return DdicDelete(kind, name, "DTEL");
            case "table":
            case "structure":
                return DdicDelete(kind, name, "TABL");
            case "table_type":
                return DdicDelete(kind, name, "TTYP");
            default:
                throw new ArgumentException(
                    "objectType must be program, include, function_module, function_group, domain, data_element, table, structure, or table_type.");
        }

        static DeleteTarget DdicDelete(string kind, string? name, string tadirObject) =>
            new(kind, CustomerName(name, kind.Replace('_', ' '), DictionaryNameMaxLength), tadirObject, "Z_MCP_DDIC_DELETE", "IV_NAME", tadirObject, false);
    }

    private static bool IsAsciiLetter(char character) => character is >= 'A' and <= 'Z';

    private static bool IsAsciiLetterOrDigit(char character) =>
        character is >= 'A' and <= 'Z' or >= '0' and <= '9';
}

internal sealed record FunctionIncludeSource(IReadOnlyList<string> Lines, int BodyStartLine);

internal sealed record ProgramCreatePlan(
    string Name,
    string Kind,
    string ProgramType,
    string Title,
    string Package,
    IReadOnlyList<string> Lines);

internal sealed record SourceUpdatePlan(
    string Name,
    string Kind,
    IReadOnlyList<string> Lines,
    bool Force,
    string? MainProgram,
    string? FunctionGroup);

internal sealed record FunctionModulePlan(
    FunctionModuleDefinition Definition,
    IReadOnlyList<string> Body);

/// <summary>
/// Delete target: <see cref="DdicObject"/> is the IV_OBJECT of Z_MCP_DDIC_DELETE (null for
/// the other helpers); <see cref="ChangesFunctionGroup"/> means the SAP session must be
/// dropped afterwards.
/// </summary>
internal sealed record DeleteTarget(
    string Kind,
    string Name,
    string? TadirObject,
    string HelperFunction,
    string NameParameter,
    string? DdicObject,
    bool ChangesFunctionGroup);
