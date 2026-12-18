using System.Collections;
using System.Globalization;
using SapAbapProject.Core.Models;

namespace SapAbapProject.RfcExtractor.Writing;

/// <summary>
/// Pure mapping from normalized write requests to RFC parameter dictionaries (the
/// shape <see cref="RfcRuntimeInvoker"/> accepts), and from RFC output back to results.
/// Only parameters and fields verified against the target system are set.
/// </summary>
internal static class RepositoryRfcPayloads
{
    // ---------------------------------------------------------------- programs

    public static Dictionary<string, object?> ProgramInsert(ProgramCreatePlan plan) => Parameters(
        ("PROGRAM_NAME", plan.Name),
        ("PROGRAM_TYPE", plan.ProgramType),
        ("DEVELOPMENT_CLASS", plan.Package),
        ("TITLE_STRING", plan.Title),
        // SUPPRESS_DIALOG avoids popups that short-dump over RFC. TEMPORARY is never
        // set: with TEMPORARY='X' the program gets no TADIR entry.
        ("SUPPRESS_DIALOG", "X"),
        ("SOURCE_EXTENDED", Lines(plan.Lines)));

    public static Dictionary<string, object?> IncludeUpdate(string includeName, string title, IReadOnlyList<string> lines) => Parameters(
        ("INCLUDE_NAME", includeName),
        ("TITLE_STRING", title),
        ("SOURCE_EXTENDED", Lines(lines)));

    public static Dictionary<string, object?> FunctionPoolInsert(FunctionGroupCreateRequest request) => Parameters(
        ("FUNCTION_POOL", request.Name),
        ("SHORT_TEXT", request.ShortText),
        ("DEVCLASS", request.Package),
        // The default 'X' skips the TADIR entry; blank creates it in DEVCLASS.
        ("SUPPRESS_CORR_CHECK", " "));

    public static Dictionary<string, object?> FunctionModuleInsert(FunctionModuleDefinition definition, IReadOnlyList<string> body)
    {
        var parameters = Parameters(
            ("FUNCNAME", definition.Name),
            ("FUNCTION_POOL", definition.FunctionGroup),
            ("SHORT_TEXT", definition.ShortText),
            ("REMOTE_CALL", definition.RemoteEnabled ? "R" : " "),
            ("SUPPRESS_CORR_CHECK", " "),
            ("SOURCE", Lines(body)));

        AddRows(parameters, "IMPORT_PARAMETER", definition.Importing.Select(p => ImportRow(p, "IMPORTING")));
        AddRows(parameters, "EXPORT_PARAMETER", definition.Exporting.Select(ExportRow));
        AddRows(parameters, "CHANGING_PARAMETER", definition.Changing.Select(p => ImportRow(p, "CHANGING")));
        AddRows(parameters, "TABLES_PARAMETER", definition.Tables.Select(TablesRow));
        AddRows(parameters, "EXCEPTION_LIST", definition.Exceptions.Select(exception => Row(("EXCEPTION", exception))));

        var documentation = definition.Importing
            .Concat(definition.Exporting)
            .Concat(definition.Changing)
            .Concat(definition.Tables)
            .Where(parameter => parameter.Description is not null)
            .Select(parameter => Row(("PARAMETER", parameter.Name), ("KIND", "P"), ("STEXT", parameter.Description)));
        AddRows(parameters, "PARAMETER_DOCU", documentation);
        return parameters;
    }

    private static Dictionary<string, object?> ImportRow(FunctionModuleParameterDefinition parameter, string kind)
    {
        var (typ, like) = RepositoryWriteRules.ParseParameterType(parameter.Type, false, $"{kind} parameter {parameter.Name}");
        return Row(
            ("PARAMETER", parameter.Name),
            ("TYP", typ),
            ("DBFIELD", like),
            ("DEFAULT", parameter.DefaultValue ?? string.Empty),
            ("OPTIONAL", parameter.Optional ? "X" : string.Empty),
            ("REFERENCE", parameter.ByValue ? string.Empty : "X"));
    }

    private static Dictionary<string, object?> ExportRow(FunctionModuleParameterDefinition parameter)
    {
        var (typ, like) = RepositoryWriteRules.ParseParameterType(parameter.Type, false, $"EXPORTING parameter {parameter.Name}");
        return Row(
            ("PARAMETER", parameter.Name),
            ("TYP", typ),
            ("DBFIELD", like),
            ("REFERENCE", parameter.ByValue ? string.Empty : "X"));
    }

    private static Dictionary<string, object?> TablesRow(FunctionModuleParameterDefinition parameter)
    {
        var (typ, like) = RepositoryWriteRules.ParseParameterType(parameter.Type, true, $"TABLES parameter {parameter.Name}");
        return Row(
            ("PARAMETER", parameter.Name),
            ("TYP", typ),
            ("DBSTRUCT", like),
            ("OPTIONAL", parameter.Optional ? "X" : string.Empty));
    }

    /// <summary>
    /// Builds an RPY_FUNCTIONMODULE_INSERT call that restores a function module from
    /// the output of RPY_FUNCTIONMODULE_READ_NEW. The interface rows are passed back
    /// unchanged (RSIMP/RSEXP/RSCHA/RSTBL/RSEXC/RSFDO have the same shape in both functions).
    /// </summary>
    public static Dictionary<string, object?> FunctionModuleReinsert(
        string functionName,
        string functionGroup,
        IReadOnlyDictionary<string, object?> readOutput,
        IReadOnlyList<string> body)
    {
        var parameters = Parameters(
            ("FUNCNAME", functionName),
            ("FUNCTION_POOL", functionGroup),
            ("SHORT_TEXT", AsString(readOutput, "SHORT_TEXT") is { Length: > 0 } text ? text : functionName),
            ("REMOTE_CALL", AsString(readOutput, "REMOTE_CALL") == "R" ? "R" : " "),
            ("SUPPRESS_CORR_CHECK", " "),
            ("SOURCE", Lines(body)));

        CopyRows(readOutput, "IMPORT_PARAMETER", parameters, "IMPORT_PARAMETER");
        CopyRows(readOutput, "EXPORT_PARAMETER", parameters, "EXPORT_PARAMETER");
        CopyRows(readOutput, "CHANGING_PARAMETER", parameters, "CHANGING_PARAMETER");
        CopyRows(readOutput, "TABLES_PARAMETER", parameters, "TABLES_PARAMETER");
        CopyRows(readOutput, "EXCEPTION_LIST", parameters, "EXCEPTION_LIST");
        CopyRows(readOutput, "DOCUMENTATION", parameters, "PARAMETER_DOCU");
        return parameters;
    }

    // ---------------------------------------------------------------- syntax check

    /// <summary>
    /// RFC_PROGRAM_CHECK_SYNTAX in "replacing" mode: <paramref name="candidateLines"/>
    /// replace include <paramref name="includeName"/> inside main program
    /// <paramref name="mainProgram"/>, whose own source is <paramref name="mainLines"/>.
    /// </summary>
    public static Dictionary<string, object?> SyntaxCheck(
        string mainProgram,
        string mainSubc,
        IReadOnlyList<string> mainLines,
        string includeName,
        string includeSubc,
        IReadOnlyList<string> candidateLines) => Parameters(
        ("GLOBAL_PROGRAM", mainProgram),
        ("SOURCE_NAME", includeName),
        ("REPLACING", "X"),
        ("TRDIR_SOURCE_ENTRY", TrdirEntry(includeName, includeSubc)),
        ("TRDIR_RAHMEN_ENTRY", TrdirEntry(mainProgram, mainSubc)),
        ("REPLACING_SOURCE", Lines(candidateLines)),
        ("SOURCE", Lines(mainLines)));

    private static Dictionary<string, object?> TrdirEntry(string name, string subc) => Row(
        ("NAME", name),
        ("SUBC", subc),
        ("FIXPT", "X"),
        ("UCCHECK", "X"));

    public static (IReadOnlyList<SyntaxCheckMessage> Errors, IReadOnlyList<SyntaxCheckMessage> Warnings) ParseSyntaxCheck(
        IReadOnlyDictionary<string, object?> output)
    {
        var errors = Messages(output, "ERROR_TABLE");
        var warnings = Messages(output, "WARNINGS_TABLE");
        var subrc = AsInt(output, "ERROR_SUBRC");

        if (subrc != 0 && errors.Count == 0)
        {
            var message = AsString(output, "ERROR_MESSAGE");
            errors =
            [
                new SyntaxCheckMessage(
                    NullIfBlank(AsString(output, "ERROR_INCLUDE")),
                    AsInt(output, "ERROR_LINE"),
                    AsInt(output, "ERROR_OFFSET"),
                    message.Length > 0 ? message : $"Syntax check failed (ERROR_SUBRC {subrc}).")
            ];
        }

        return (errors, warnings);
    }

    private static List<SyntaxCheckMessage> Messages(IReadOnlyDictionary<string, object?> output, string table) =>
        RowsOf(output, table)
            .Select(row => new SyntaxCheckMessage(
                NullIfBlank(AsString(row, "INCNAME")),
                AsInt(row, "LINE"),
                AsInt(row, "COL"),
                AsString(row, "MESSAGE")))
            .Where(message => message.Message.Length > 0)
            .ToList();

    // ---------------------------------------------------------------- dictionary

    private static readonly Dictionary<string, int> FixedLengthTypes = new(StringComparer.Ordinal)
    {
        ["DATS"] = 8,
        ["TIMS"] = 6,
        ["INT1"] = 3,
        ["INT2"] = 5,
        ["INT4"] = 10,
        ["INT8"] = 19,
        ["FLTP"] = 16,
        ["CUKY"] = 5,
        ["UNIT"] = 3,
        ["LANG"] = 1,
        ["CLNT"] = 3,
        ["ACCP"] = 6,
    };

    private static readonly HashSet<string> VariableLengthTypes = new(StringComparer.Ordinal)
    {
        "CHAR", "NUMC", "DEC", "CURR", "QUAN", "RAW", "SSTR", "STRG",
    };

    /// <summary>Z_MCP_DDIC_PUT_DOMAIN parameters (IS_DD01V, IT_DD07V).</summary>
    public static Dictionary<string, object?> DomainPut(DomainDefinition definition, string language)
    {
        var name = RepositoryWriteRules.CustomerName(definition.Name, "Domain", RepositoryWriteRules.DictionaryNameMaxLength);
        var text = RepositoryWriteRules.Text(definition.Description, "Description", RepositoryWriteRules.DdicTextMaxLength);
        var dataType = (definition.DataType ?? string.Empty).Trim().ToUpperInvariant();

        int length;
        if (FixedLengthTypes.TryGetValue(dataType, out var fixedLength))
        {
            if (definition.Length != 0 && definition.Length != fixedLength)
                throw new ArgumentException($"Data type {dataType} always has length {fixedLength}.");
            length = fixedLength;
        }
        else if (VariableLengthTypes.Contains(dataType))
        {
            length = definition.Length;
            if (dataType == "STRG" ? length < 0 : length < 1)
                throw new ArgumentException($"Data type {dataType} needs a positive length.");
        }
        else
        {
            throw new ArgumentException(
                $"Unsupported data type '{definition.DataType}'. Use a Dictionary type code: CHAR, NUMC, DATS, TIMS, DEC, CURR, QUAN, INT1, INT2, INT4, INT8, FLTP, CUKY, UNIT, LANG, CLNT, ACCP, RAW, SSTR, STRG.");
        }

        if (definition.Decimals < 0 || definition.Decimals > length)
            throw new ArgumentException("decimals must be between 0 and the length.");
        if (definition.Decimals > 0 && dataType is not ("DEC" or "CURR" or "QUAN" or "FLTP"))
            throw new ArgumentException($"Data type {dataType} has no decimals.");

        var outputLength = definition.OutputLength ?? DefaultOutputLength(dataType, length, definition.Decimals);
        if (outputLength < 0)
            throw new ArgumentException("outputLength cannot be negative.");

        var fixedValues = new List<object?>();
        var position = 0;
        foreach (var value in definition.FixedValues ?? [])
        {
            position++;
            var low = (value.Low ?? string.Empty).Trim();
            var high = (value.High ?? string.Empty).Trim();
            if (low.Length == 0)
                throw new ArgumentException($"Fixed value {position} needs a value (low).");
            if (low.Length > 10 || high.Length > 10)
                throw new ArgumentException($"Fixed value {position} is longer than 10 characters.");
            if (length > 0 && (low.Length > length || high.Length > length))
                throw new ArgumentException($"Fixed value '{low}' is longer than the domain length {length}.");
            var valueText = string.IsNullOrWhiteSpace(value.Text) ? string.Empty : value.Text!.Trim();
            if (valueText.Length > RepositoryWriteRules.DdicTextMaxLength)
                throw new ArgumentException($"Text of fixed value '{low}' is longer than {RepositoryWriteRules.DdicTextMaxLength} characters.");

            fixedValues.Add(Row(
                ("DOMNAME", name),
                ("VALPOS", position.ToString("D4", CultureInfo.InvariantCulture)),
                ("DDLANGUAGE", language),
                ("DOMVALUE_L", low),
                ("DOMVALUE_H", high),
                ("DDTEXT", valueText)));
        }

        var parameters = Parameters(
            ("IV_NAME", name),
            ("IV_DEVCLASS", RepositoryWriteRules.LocalPackage(definition.Package)),
            ("IV_ACTIVATE", "X"),
            ("IS_DD01V", Row(
                ("DOMNAME", name),
                ("DDLANGUAGE", language),
                ("DATATYPE", dataType),
                ("LENG", length.ToString("D6", CultureInfo.InvariantCulture)),
                ("OUTPUTLEN", outputLength.ToString("D6", CultureInfo.InvariantCulture)),
                ("DECIMALS", definition.Decimals.ToString("D6", CultureInfo.InvariantCulture)),
                ("LOWERCASE", definition.Lowercase ? "X" : string.Empty),
                ("DDTEXT", text))));
        if (fixedValues.Count > 0)
            parameters["IT_DD07V"] = fixedValues;
        return parameters;
    }

    private static int DefaultOutputLength(string dataType, int length, int decimals) => dataType switch
    {
        "DEC" or "CURR" or "QUAN" => length + (decimals > 0 ? 1 : 0) + Math.Max(0, (length - decimals - 1) / 3) + 1,
        "DATS" => 10,
        "TIMS" => 8,
        _ => length,
    };

    /// <summary>Z_MCP_DDIC_PUT_DTEL parameters (IS_DD04V). Only domain-based data elements.</summary>
    public static Dictionary<string, object?> DataElementPut(DataElementDefinition definition, string language)
    {
        var name = RepositoryWriteRules.CustomerName(definition.Name, "Data element", RepositoryWriteRules.DictionaryNameMaxLength);
        var domain = RepositoryWriteRules.TypeName(definition.Domain, "Domain", RepositoryWriteRules.DictionaryNameMaxLength);
        var shortLabel = RepositoryWriteRules.Text(definition.ShortLabel, "Short label", 10);
        var mediumLabel = RepositoryWriteRules.Text(definition.MediumLabel, "Medium label", 20);
        var longLabel = RepositoryWriteRules.Text(definition.LongLabel, "Long label", 40);
        var heading = RepositoryWriteRules.Text(definition.HeadingLabel, "Heading", 55);

        return Parameters(
            ("IV_NAME", name),
            ("IV_DEVCLASS", RepositoryWriteRules.LocalPackage(definition.Package)),
            ("IV_ACTIVATE", "X"),
            ("IS_DD04V", Row(
                ("ROLLNAME", name),
                ("DDLANGUAGE", language),
                ("DOMNAME", domain),
                ("DDTEXT", RepositoryWriteRules.Text(definition.Description, "Description", RepositoryWriteRules.DdicTextMaxLength)),
                ("REPTEXT", heading),
                ("SCRTEXT_S", shortLabel),
                ("SCRTEXT_M", mediumLabel),
                ("SCRTEXT_L", longLabel),
                ("HEADLEN", LabelLength(heading, 10, 55)),
                ("SCRLEN1", LabelLength(shortLabel, 10, 10)),
                ("SCRLEN2", LabelLength(mediumLabel, 15, 20)),
                ("SCRLEN3", LabelLength(longLabel, 20, 40)))));
    }

    private static string LabelLength(string label, int minimum, int maximum) =>
        Math.Min(Math.Max(label.Length, minimum), maximum).ToString("D2", CultureInfo.InvariantCulture);

    /// <summary>Z_MCP_DDIC_PUT_TABLE parameters for a structure (TABCLASS INTTAB) whose components are data elements.</summary>
    public static Dictionary<string, object?> StructurePut(StructureDefinition definition, string language)
    {
        var name = RepositoryWriteRules.CustomerName(definition.Name, "Structure", RepositoryWriteRules.DictionaryNameMaxLength);
        if (definition.Fields is not { Count: > 0 })
            throw new ArgumentException("A structure needs at least one field.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fields = new List<object?>();
        for (var index = 0; index < definition.Fields.Count; index++)
        {
            var field = definition.Fields[index];
            var fieldName = RepositoryWriteRules.Identifier(field.Name, "Field");
            if (!seen.Add(fieldName))
                throw new ArgumentException($"Field '{fieldName}' is defined more than once.");
            fields.Add(Row(
                ("TABNAME", name),
                ("FIELDNAME", fieldName),
                ("POSITION", (index + 1).ToString("D4", CultureInfo.InvariantCulture)),
                ("ROLLNAME", RepositoryWriteRules.TypeName(field.DataElement, $"Data element of field {fieldName}", RepositoryWriteRules.DictionaryNameMaxLength)),
                ("COMPTYPE", "E")));
        }

        return Parameters(
            ("IV_NAME", name),
            ("IV_DEVCLASS", RepositoryWriteRules.LocalPackage(definition.Package)),
            ("IV_ACTIVATE", "X"),
            ("IS_DD02V", Row(
                ("TABNAME", name),
                ("DDLANGUAGE", language),
                ("TABCLASS", "INTTAB"),
                ("DDTEXT", RepositoryWriteRules.Text(definition.Description, "Description", RepositoryWriteRules.DdicTextMaxLength)),
                ("EXCLASS", "1"))),
            ("IT_DD03P", fields));
    }

    private static readonly HashSet<string> DeliveryClasses = new(StringComparer.Ordinal) { "A", "C", "L" };

    /// <summary>
    /// Z_MCP_DDIC_PUT_TABLE parameters for a transparent table whose fields are data
    /// elements. Key fields must come first; a leading MANDT key field makes the table
    /// client-dependent.
    /// </summary>
    public static Dictionary<string, object?> TablePut(TableDefinition definition, string language)
    {
        // DB table names are limited to 16 characters.
        var name = RepositoryWriteRules.CustomerName(definition.Name, "Table", 16);
        if (definition.Fields is not { Count: > 0 })
            throw new ArgumentException("A table needs at least one field.");
        if (!definition.Fields[0].IsKey)
            throw new ArgumentException("A table needs at least one key field, and key fields must come first.");

        var deliveryClass = (definition.DeliveryClass ?? string.Empty).Trim().ToUpperInvariant();
        if (!DeliveryClasses.Contains(deliveryClass))
            throw new ArgumentException("deliveryClass must be A (application data), C (customizing), or L (temporary data).");
        var dataClass = RepositoryWriteRules.Identifier(definition.DataClass, "Data class", 5);
        var sizeCategory = (definition.SizeCategory ?? string.Empty).Trim();
        if (sizeCategory.Length != 1 || sizeCategory[0] < '0' || sizeCategory[0] > '9')
            throw new ArgumentException("sizeCategory must be a single digit 0-9.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fields = new List<object?>();
        var keyEnded = false;
        for (var index = 0; index < definition.Fields.Count; index++)
        {
            var field = definition.Fields[index];
            var fieldName = RepositoryWriteRules.Identifier(field.Name, "Field", 16);
            if (!seen.Add(fieldName))
                throw new ArgumentException($"Field '{fieldName}' is defined more than once.");
            if (!field.IsKey)
                keyEnded = true;
            else if (keyEnded)
                throw new ArgumentException($"Key field '{fieldName}' must come before all non-key fields.");

            var referenceTable = string.IsNullOrWhiteSpace(field.ReferenceTable)
                ? string.Empty
                : RepositoryWriteRules.TypeName(field.ReferenceTable, $"Reference table of field {fieldName}", RepositoryWriteRules.DictionaryNameMaxLength);
            var referenceField = string.IsNullOrWhiteSpace(field.ReferenceField)
                ? string.Empty
                : RepositoryWriteRules.Identifier(field.ReferenceField, $"Reference field of field {fieldName}");
            if ((referenceTable.Length == 0) != (referenceField.Length == 0))
                throw new ArgumentException($"Field '{fieldName}': referenceTable and referenceField must be given together.");

            fields.Add(Row(
                ("TABNAME", name),
                ("FIELDNAME", fieldName),
                ("POSITION", (index + 1).ToString("D4", CultureInfo.InvariantCulture)),
                ("KEYFLAG", field.IsKey ? "X" : string.Empty),
                ("NOTNULL", field.IsKey ? "X" : string.Empty),
                ("ROLLNAME", RepositoryWriteRules.TypeName(field.DataElement, $"Data element of field {fieldName}", RepositoryWriteRules.DictionaryNameMaxLength)),
                ("COMPTYPE", "E"),
                ("REFTABLE", referenceTable),
                ("REFFIELD", referenceField)));
        }

        var first = definition.Fields[0];
        var clientDependent = string.Equals(first.Name?.Trim(), "MANDT", StringComparison.OrdinalIgnoreCase)
                              && string.Equals(first.DataElement?.Trim(), "MANDT", StringComparison.OrdinalIgnoreCase);

        return Parameters(
            ("IV_NAME", name),
            ("IV_DEVCLASS", RepositoryWriteRules.LocalPackage(definition.Package)),
            ("IV_ACTIVATE", "X"),
            ("IS_DD02V", Row(
                ("TABNAME", name),
                ("DDLANGUAGE", language),
                ("TABCLASS", "TRANSP"),
                ("CLIDEP", clientDependent ? "X" : string.Empty),
                ("DDTEXT", RepositoryWriteRules.Text(definition.Description, "Description", RepositoryWriteRules.DdicTextMaxLength)),
                ("CONTFLAG", deliveryClass),
                ("EXCLASS", "1"))),
            ("IS_DD09L", Row(
                ("TABNAME", name),
                ("TABKAT", sizeCategory),
                ("TABART", dataClass),
                ("BUFALLOW", "N"))),
            ("IT_DD03P", fields));
    }

    /// <summary>Z_MCP_DDIC_PUT_TTYP parameters: standard table with default key of a Dictionary structure.</summary>
    public static Dictionary<string, object?> TableTypePut(TableTypeDefinition definition, string language)
    {
        var name = RepositoryWriteRules.CustomerName(definition.Name, "Table type", RepositoryWriteRules.DictionaryNameMaxLength);
        return Parameters(
            ("IV_NAME", name),
            ("IV_DEVCLASS", RepositoryWriteRules.LocalPackage(definition.Package)),
            ("IV_ACTIVATE", "X"),
            ("IS_DD40V", Row(
                ("TYPENAME", name),
                ("DDLANGUAGE", language),
                ("ROWTYPE", RepositoryWriteRules.TypeName(definition.RowType, "Row type", RepositoryWriteRules.DictionaryNameMaxLength)),
                ("ROWKIND", "S"),
                ("DATATYPE", "STRU"),
                ("ACCESSMODE", "T"),
                ("KEYDEF", "D"),
                ("KEYKIND", "N"),
                ("DDTEXT", RepositoryWriteRules.Text(definition.Description, "Description", RepositoryWriteRules.DdicTextMaxLength)))));
    }

    public static Dictionary<string, object?> Delete(DeleteTarget target)
    {
        var parameters = Parameters((target.NameParameter, target.Name));
        if (target.DdicObject is not null)
            parameters["IV_OBJECT"] = target.DdicObject;
        return parameters;
    }

    // ---------------------------------------------------------------- helpers

    public static List<object?> Lines(IEnumerable<string> lines) =>
        lines.Select(line => (object?)Row(("LINE", line))).ToList();

    public static Dictionary<string, object?> Row(params (string Key, object? Value)[] values) =>
        Parameters(values);

    private static Dictionary<string, object?> Parameters(params (string Key, object? Value)[] values)
    {
        var dictionary = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
            dictionary[key] = value;
        return dictionary;
    }

    private static void AddRows(Dictionary<string, object?> parameters, string name, IEnumerable<Dictionary<string, object?>> rows)
    {
        var list = rows.Select(row => (object?)row).ToList();
        if (list.Count > 0)
            parameters[name] = list;
    }

    private static void CopyRows(IReadOnlyDictionary<string, object?> source, string sourceName, Dictionary<string, object?> target, string targetName)
    {
        var rows = RowsOf(source, sourceName)
            .Select(row => (object?)row.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count > 0)
            target[targetName] = rows;
    }

    public static IReadOnlyList<IReadOnlyDictionary<string, object?>> RowsOf(IReadOnlyDictionary<string, object?> output, string name)
    {
        if (!output.TryGetValue(name, out var value) || value is not IEnumerable rows || value is string)
            return [];

        var result = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var row in rows)
        {
            if (row is IReadOnlyDictionary<string, object?> dictionary)
                result.Add(dictionary);
        }

        return result;
    }

    /// <summary>Lines of a table whose rows have a LINE field (ABAPSOURCE, RSSOURCE, ...).</summary>
    public static List<string> LinesOf(IReadOnlyDictionary<string, object?> output, string name) =>
        RowsOf(output, name)
            .Select(row => row.TryGetValue("LINE", out var line) && line is not null
                // Keep the indentation: only trailing blanks are insignificant.
                ? (Convert.ToString(line, CultureInfo.InvariantCulture) ?? string.Empty).TrimEnd()
                : string.Empty)
            .ToList();

    public static string AsString(IReadOnlyDictionary<string, object?> values, string key) =>
        values.TryGetValue(key, out var value) && value is not null
            ? (Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Trim()
            : string.Empty;

    public static int AsInt(IReadOnlyDictionary<string, object?> values, string key)
    {
        if (!values.TryGetValue(key, out var value) || value is null)
            return 0;
        if (value is int integer)
            return integer;
        return int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }

    private static string? NullIfBlank(string value) => value.Length == 0 ? null : value;
}
