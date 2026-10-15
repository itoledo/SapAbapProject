using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;
using SapNwRfc;
using SapNwRfc.Exceptions;

namespace SapAbapProject.RfcExtractor.Extractors;

internal abstract class BaseExtractor : IObjectExtractor
{
    protected readonly SapConnection Connection;
    protected readonly IReadOnlyList<string> DescriptionLanguages;
    private readonly Dictionary<string, bool> _remoteEnabled = new(StringComparer.OrdinalIgnoreCase);

    protected BaseExtractor(SapConnection connection, IReadOnlyList<string>? descriptionLanguages = null)
    {
        Connection = connection;
        DescriptionLanguages = descriptionLanguages is { Count: > 0 } ? descriptionLanguages : new[] { "E" };
    }

    /// <summary>
    /// Reads description rows trying each configured language in order. Returns
    /// the first non-empty result, or an empty list if none of the languages match.
    /// </summary>
    protected IReadOnlyList<Dictionary<string, string>> ReadTableInLanguages(
        string tableName,
        string[] fields,
        string baseWhere,
        string languageField,
        int maxRows = 10000)
    {
        foreach (var lang in DescriptionLanguages)
        {
            var where = string.IsNullOrEmpty(baseWhere)
                ? $"{languageField} = '{lang}'"
                : $"{baseWhere} AND {languageField} = '{lang}'";
            var rows = ReadTable(tableName, fields, where, maxRows);
            if (rows.Count > 0) return rows;
        }
        return Array.Empty<Dictionary<string, string>>();
    }

    /// <summary>
    /// True for errors a fallback chain may swallow. A lost connection is never
    /// recoverable here: it must reach <see cref="AbapObjectExtractor"/> so the
    /// connection is replaced instead of returning partial results.
    /// </summary>
    protected static bool IsRecoverable(Exception exception) =>
        exception is not SapException sapException || !SapErrorClassifier.IsConnectionLost(sapException);

    /// <summary>
    /// Reads rows whose <paramref name="keyField"/> is one of <paramref name="keys"/>,
    /// using <c>IN (...)</c> lists in chunks. Replaces one RFC round trip per key
    /// with one per chunk, which matters on high-latency (SAProuter) links.
    /// </summary>
    protected IReadOnlyList<Dictionary<string, string>> ReadTableIn(
        string tableName,
        string[] fields,
        string keyField,
        IEnumerable<string> keys,
        string? extraWhere = null,
        int chunkSize = 50)
    {
        var distinctKeys = keys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var result = new List<Dictionary<string, string>>();
        for (var start = 0; start < distinctKeys.Count; start += chunkSize)
        {
            var chunk = distinctKeys.Skip(start).Take(chunkSize);
            var where = $"{keyField} IN ({string.Join(", ", chunk.Select(key => $"'{SapRfcQuery.Literal(key)}'"))})";
            if (!string.IsNullOrEmpty(extraWhere))
                where += $" AND {extraWhere}";
            result.AddRange(ReadTable(tableName, fields, where));
        }
        return result;
    }

    /// <summary>
    /// Batch version of <see cref="ReadTableInLanguages"/>: returns the first
    /// non-empty text per key, trying each description language in order and
    /// only querying keys that are still missing.
    /// </summary>
    protected Dictionary<string, string> ReadTextsInLanguages(
        string tableName,
        string keyField,
        string textField,
        string languageField,
        IEnumerable<string> keys,
        string? extraWhere = null)
    {
        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keyList = keys.ToList();
        foreach (var language in DescriptionLanguages)
        {
            var missing = keyList.Where(key => !texts.ContainsKey(key)).ToList();
            if (missing.Count == 0)
                break;

            var where = $"{languageField} = '{language}'";
            if (!string.IsNullOrEmpty(extraWhere))
                where += $" AND {extraWhere}";

            foreach (var row in ReadTableIn(tableName, [keyField, textField], keyField, missing, where))
            {
                var key = row.GetValueOrDefault(keyField, "").Trim();
                var text = row.GetValueOrDefault(textField, "").Trim();
                if (key.Length > 0 && text.Length > 0 && !texts.ContainsKey(key))
                    texts[key] = text;
            }
        }
        return texts;
    }

    public abstract AbapObjectType ObjectType { get; }

    public abstract Task<IReadOnlyList<AbapObject>> ExtractAsync(
        ImportOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Calls RFC_READ_TABLE to read rows from an SAP table with optional filter.
    /// Default <paramref name="maxRows"/> is 10000 — some SAP systems interpret
    /// <c>ROWCOUNT=0</c> as "return zero rows" rather than "no limit".
    /// </summary>
    protected IReadOnlyList<Dictionary<string, string>> ReadTable(
        string tableName,
        string[] fields,
        string? whereClause = null,
        int maxRows = 10000)
    {
        using var function = Connection.CreateFunction("RFC_READ_TABLE");
        var output = function.Invoke<RfcReadTableOutput>(new RfcReadTableInput
        {
            QueryTable = tableName,
            Delimiter = "|",
            RowCount = maxRows,
            Fields = fields.Select(f => new RfcTableField { FieldName = f }).ToArray(),
            Options = string.IsNullOrEmpty(whereClause)
                ? []
                : SplitWhereClause(whereClause!),
        });

        var data = output.Data ?? [];
        var fieldList = output.Fields ?? [];

        var result = new List<Dictionary<string, string>>();
        foreach (var row in data)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var values = row.Wa.Split('|');
            for (int i = 0; i < fieldList.Length && i < values.Length; i++)
            {
                dict[fieldList[i].FieldName.Trim()] = values[i].Trim();
            }
            result.Add(dict);
        }
        return result;
    }

    /// <summary>
    /// Calls RFC_READ_TABLE and returns both the field metadata and the rows.
    /// Used by the public ReadTableAsync escape hatch.
    /// </summary>
    internal TableReadResult ReadTableWithMetadata(
        string tableName,
        IReadOnlyList<string> fields,
        string? whereClause,
        int maxRows,
        int rowSkip)
    {
        using var function = Connection.CreateFunction("RFC_READ_TABLE");
        var output = function.Invoke<RfcReadTableOutput>(new RfcReadTableInput
        {
            QueryTable = tableName,
            Delimiter = "|",
            RowCount = maxRows,
            RowSkips = rowSkip,
            Fields = fields.Select(f => new RfcTableField { FieldName = f }).ToArray(),
            Options = string.IsNullOrEmpty(whereClause)
                ? []
                : SplitWhereClause(whereClause!),
        });

        var data = output.Data ?? [];
        var fieldList = output.Fields ?? [];

        var fieldInfos = fieldList.Select(f => new TableReadField(
            Name: f.FieldName.Trim(),
            Type: f.Type.Trim(),
            Length: int.TryParse(f.Length.Trim(), out var len) ? len : 0,
            Offset: int.TryParse(f.Offset.Trim(), out var off) ? off : 0,
            Description: string.IsNullOrWhiteSpace(f.FieldText) ? null : f.FieldText.Trim()
        )).ToList();

        var rows = new List<IReadOnlyDictionary<string, string>>();
        foreach (var row in data)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var values = row.Wa.Split('|');
            for (int i = 0; i < fieldInfos.Count && i < values.Length; i++)
            {
                dict[fieldInfos[i].Name] = values[i].Trim();
            }
            rows.Add(dict);
        }

        return new TableReadResult(fieldInfos, rows);
    }

    /// <summary>
    /// Reads the expanded field list (includes and appends resolved) of a table,
    /// view, or structure via DDIF_FIELDINFO_GET — the same source RFC_READ_TABLE
    /// uses internally. Returns null when the object does not exist or is inactive,
    /// and an empty list when DDIF_FIELDINFO_GET cannot be called over RFC.
    /// </summary>
    internal IReadOnlyList<DdicField>? ReadFieldCatalog(string tableName)
    {
        if (!IsRemoteEnabled("DDIF_FIELDINFO_GET", whenUnknown: false))
            return [];

        try
        {
            using var function = Connection.CreateFunction("DDIF_FIELDINFO_GET");
            var output = function.Invoke<DdifFieldInfoOutput>(new DdifFieldInfoInput { TableName = tableName });
            return (output.Fields ?? [])
                .Select(field => new DdicField(
                    Name: field.FieldName.Trim(),
                    InternalType: field.InternalType.Length > 0 ? field.InternalType[0] : ' ',
                    DataType: field.DataType.Trim(),
                    Length: int.TryParse(field.Length.Trim(), out var length) ? length : 0,
                    Description: string.IsNullOrWhiteSpace(field.FieldText) ? null : field.FieldText.Trim()))
                .ToList();
        }
        catch (SapException ex) when (SapErrorClassifier.HasAbapException(ex, "NOT_FOUND"))
        {
            return null;
        }
    }

    /// <summary>
    /// Returns TFDIR-FMODE for a function module ("R" = remote-enabled, blank =
    /// local only), or null when the function module does not exist.
    /// </summary>
    internal string? ReadFunctionMode(string functionName)
    {
        var rows = ReadTable("TFDIR", ["FUNCNAME", "FMODE"], $"FUNCNAME = '{SapRfcQuery.Literal(functionName)}'", 1);
        return rows.Count == 0 ? null : rows[0].GetValueOrDefault("FMODE", "").Trim();
    }

    /// <summary>
    /// Reads ABAP program or include source. Prefers RPY_PROGRAM_READ (lines up
    /// to 255 characters) and falls back to RFC_READ_REPORT only when
    /// RPY_PROGRAM_READ is not remote-enabled. Returns null when the program
    /// does not exist.
    /// </summary>
    internal IReadOnlyList<string>? ReadProgramSource(string programName)
    {
        if (IsRemoteEnabled("RPY_PROGRAM_READ", whenUnknown: true))
        {
            try
            {
                using var function = Connection.CreateFunction("RPY_PROGRAM_READ");
                var input = new RpyProgramReadInput { ProgramName = programName };
                if (function.HasParameter("SOURCE_EXTENDED"))
                {
                    var extended = function.Invoke<RpyProgramReadExtendedOutput>(input);
                    if (extended.SourceExtended is { Length: > 0 })
                        return extended.SourceExtended.Select(line => line.Line.TrimEnd()).ToList();
                    if (extended.Source is { Length: > 0 })
                        return extended.Source.Select(line => line.Line.TrimEnd()).ToList();
                    return null;
                }

                var basic = function.Invoke<RpyProgramReadOutput>(input);
                return basic.Source is { Length: > 0 }
                    ? basic.Source.Select(line => line.Line.TrimEnd()).ToList()
                    : null;
            }
            catch (SapException ex) when (SapErrorClassifier.HasAbapException(ex, "NOT_FOUND"))
            {
                return null;
            }
        }

        using var readReport = Connection.CreateFunction("RFC_READ_REPORT");
        var output = readReport.Invoke<ReadReportOutput>(new ReadReportInput { ProgramName = programName });
        return output.Source is { Length: > 0 }
            ? output.Source.Select(line => line.Line.TrimEnd()).ToList()
            : null;
    }

    /// <summary>
    /// Cached TFDIR check. <paramref name="whenUnknown"/> is returned when TFDIR
    /// cannot be read (for example missing S_TABU authorization).
    /// </summary>
    private bool IsRemoteEnabled(string functionName, bool whenUnknown)
    {
        if (!_remoteEnabled.TryGetValue(functionName, out var enabled))
        {
            try
            {
                enabled = ReadFunctionMode(functionName) == "R";
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                enabled = whenUnknown;
            }
            _remoteEnabled[functionName] = enabled;
        }
        return enabled;
    }

    /// <summary>
    /// Splits a WHERE clause into 72-character chunks as required by RFC_READ_TABLE OPTIONS parameter.
    /// </summary>
    private static RfcReadTableOption[] SplitWhereClause(string where)
    {
        var options = new List<RfcReadTableOption>();
        var remaining = where.Trim();
        while (remaining.Length > 72)
        {
            var splitAt = remaining.LastIndexOf(' ', 71);
            if (splitAt <= 0)
                splitAt = 72;

            var chunk = remaining.Substring(0, splitAt).TrimEnd();
            options.Add(new RfcReadTableOption { Text = chunk });
            remaining = remaining.Substring(splitAt).TrimStart();
        }

        if (remaining.Length > 0)
            options.Add(new RfcReadTableOption { Text = remaining });

        return options.ToArray();
    }
}

// Output model for RFC_READ_TABLE
internal sealed class RfcReadTableOutput
{
    [SapName("DATA")]
    public RfcReadTableDataRow[] Data { get; set; } = [];

    [SapName("FIELDS")]
    public RfcReadTableFieldInfo[] Fields { get; set; } = [];
}

// Input/output models for RFC_READ_TABLE
internal sealed class RfcReadTableInput
{
    [SapName("QUERY_TABLE")]
    public string QueryTable { get; set; } = string.Empty;

    [SapName("DELIMITER")]
    public string Delimiter { get; set; } = "|";

    [SapName("ROWCOUNT")]
    public int RowCount { get; set; }

    [SapName("ROWSKIPS")]
    public int RowSkips { get; set; }

    [SapName("FIELDS")]
    public RfcTableField[] Fields { get; set; } = [];

    [SapName("OPTIONS")]
    public RfcReadTableOption[] Options { get; set; } = [];
}

internal sealed class RfcTableField
{
    [SapName("FIELDNAME")]
    public string FieldName { get; set; } = string.Empty;
}

internal sealed class RfcReadTableOption
{
    [SapName("TEXT")]
    public string Text { get; set; } = string.Empty;
}

internal sealed class RfcReadTableDataRow
{
    [SapName("WA")]
    public string Wa { get; set; } = string.Empty;
}

// DDIF_FIELDINFO_GET models
internal sealed class DdifFieldInfoInput
{
    [SapName("TABNAME")]
    public string TableName { get; set; } = string.Empty;
}

internal sealed class DdifFieldInfoOutput
{
    [SapName("DFIES_TAB")]
    public DfiesRow[] Fields { get; set; } = [];
}

internal sealed class DfiesRow
{
    [SapName("FIELDNAME")]
    public string FieldName { get; set; } = string.Empty;

    [SapName("LENG")]
    public string Length { get; set; } = string.Empty;

    [SapName("INTTYPE")]
    public string InternalType { get; set; } = string.Empty;

    [SapName("DATATYPE")]
    public string DataType { get; set; } = string.Empty;

    [SapName("FIELDTEXT")]
    public string FieldText { get; set; } = string.Empty;
}

// RPY_PROGRAM_READ models
internal sealed class RpyProgramReadInput
{
    [SapName("PROGRAM_NAME")]
    public string ProgramName { get; set; } = string.Empty;

    [SapName("ONLY_SOURCE")]
    public string OnlySource { get; set; } = "X";

    [SapName("WITH_INCLUDELIST")]
    public string WithIncludeList { get; set; } = " ";
}

internal sealed class RpyProgramReadOutput
{
    [SapName("SOURCE")]
    public SourceLine[] Source { get; set; } = [];
}

internal sealed class RpyProgramReadExtendedOutput
{
    [SapName("SOURCE")]
    public SourceLine[] Source { get; set; } = [];

    [SapName("SOURCE_EXTENDED")]
    public SourceLine[] SourceExtended { get; set; } = [];
}

internal sealed class RfcReadTableFieldInfo
{
    [SapName("FIELDNAME")]
    public string FieldName { get; set; } = string.Empty;

    [SapName("OFFSET")]
    public string Offset { get; set; } = string.Empty;

    [SapName("LENGTH")]
    public string Length { get; set; } = string.Empty;

    [SapName("TYPE")]
    public string Type { get; set; } = string.Empty;

    [SapName("FIELDTEXT")]
    public string FieldText { get; set; } = string.Empty;
}
