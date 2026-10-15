using System.Text;
using System.Text.RegularExpressions;

namespace SapAbapProject.RfcExtractor.Extractors;

/// <summary>One field of a table or view as reported by DDIF_FIELDINFO_GET (DFIES).</summary>
internal sealed record DdicField(
    string Name,
    char InternalType,
    string DataType,
    int Length,
    string? Description);

/// <summary>
/// Validates RFC_READ_TABLE requests against the dictionary before they reach SAP.
/// RFC_READ_TABLE raises message-less exceptions for bad field lists and, on some
/// releases, short-dumps on a bad WHERE clause, which closes the RFC session.
/// Rejecting those requests locally gives the caller an actionable message and
/// keeps the connection alive.
/// </summary>
internal static class RfcReadTableGuard
{
    /// <summary>Width of RFC_READ_TABLE's DATA-WA row (TAB512).</summary>
    internal const int MaxRowWidth = 512;

    // Types RFC_READ_TABLE cannot copy into its flat character buffer:
    // g = STRING, y = XSTRING, h = internal table, v = deep structure, r = reference.
    private const string DeepTypes = "gyhvr";

    private static readonly HashSet<string> WhereKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "AND", "OR", "NOT", "NULL", "IS", "IN", "LIKE", "BETWEEN", "ESCAPE",
        "EQ", "NE", "LT", "GT", "LE", "GE",
    };

    private static readonly Regex ComparedIdentifier = new(
        @"(?<![\w/~])(?<name>[A-Za-z_/][\w/]*)\s*(?:=|<>|<=|>=|<|>|\b(?:EQ|NE|LT|GT|LE|GE|LIKE|IN|BETWEEN|IS)\b|\bNOT\s+(?:LIKE|IN|BETWEEN)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static void Validate(
        string tableName,
        IReadOnlyList<DdicField> catalog,
        IReadOnlyList<string> requestedFields,
        string? whereClause)
    {
        var fields = catalog
            .Where(field => field.Name.Length > 0 && field.Name[0] != '.')
            .ToList();
        if (fields.Count == 0)
            return;

        var byName = fields
            .GroupBy(field => field.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var unknown = requestedFields.Where(name => !byName.ContainsKey(name)).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException(
                $"Unknown field(s) for {tableName}: {string.Join(", ", unknown)}. " +
                $"{SuggestFields(unknown, fields)}Call sap_get_table to see the full field list.",
                "fields");
        }

        var selected = requestedFields.Count > 0
            ? requestedFields.Select(name => byName[name]).ToList()
            : fields;

        var deep = selected.Where(field => DeepTypes.IndexOf(field.InternalType) >= 0).ToList();
        if (deep.Count > 0)
        {
            var prefix = requestedFields.Count > 0
                ? "RFC_READ_TABLE cannot read"
                : $"No fields were specified, so all fields of {tableName} would be read, but RFC_READ_TABLE cannot read";
            throw new ArgumentException(
                $"{prefix} STRING/XSTRING or deep fields: " +
                $"{string.Join(", ", deep.Select(field => $"{field.Name} ({field.DataType})"))}. " +
                "Pass an explicit field list without them.",
                "fields");
        }

        var width = selected.Sum(field => field.Length) + Math.Max(selected.Count - 1, 0);
        if (width > MaxRowWidth)
        {
            var widest = selected
                .OrderByDescending(field => field.Length)
                .Take(5)
                .Select(field => $"{field.Name} ({field.Length})");
            var prefix = requestedFields.Count > 0
                ? $"The requested fields need {width} characters per row"
                : $"No fields were specified, so all {selected.Count} fields of {tableName} would be read ({width} characters per row)";
            throw new ArgumentException(
                $"{prefix}, but RFC_READ_TABLE returns at most {MaxRowWidth} (it would fail with DATA_BUFFER_EXCEEDED). " +
                $"Request fewer or narrower fields and page with several calls if needed. Widest fields: {string.Join(", ", widest)}.",
                "fields");
        }

        if (!string.IsNullOrWhiteSpace(whereClause))
            ValidateWhere(tableName, whereClause!, byName, fields);
    }

    private static void ValidateWhere(
        string tableName,
        string whereClause,
        IReadOnlyDictionary<string, DdicField> byName,
        IReadOnlyList<DdicField> fields)
    {
        var code = StripLiterals(whereClause, out var unterminatedLiteral);
        if (unterminatedLiteral)
            throw InvalidWhere("it has an unterminated string literal. Quote values with single quotes and double embedded quotes ('O''BRIEN').");

        if (code.IndexOf('"') >= 0)
            throw InvalidWhere("ABAP SQL string literals use single quotes, not double quotes.");

        foreach (var (token, hint) in new[]
        {
            ("==", "use '=' (or EQ)"),
            ("!=", "use '<>' (or NE)"),
            ("&&", "use AND"),
            ("||", "use OR"),
            (";", "remove the ';'"),
        })
        {
            if (code.Contains(token))
                throw InvalidWhere($"'{token}' is not ABAP SQL syntax; {hint}.");
        }

        if (Regex.IsMatch(code, @"\b(SELECT|ORDER\s+BY|GROUP\s+BY|LIMIT|UP\s+TO|WHERE)\b", RegexOptions.IgnoreCase))
            throw InvalidWhere("pass only the condition itself, without SELECT, WHERE, ORDER BY, GROUP BY, LIMIT, or UP TO.");

        if (Regex.IsMatch(code, @"^\s*(AND|OR)\b|\b(AND|OR|NOT)\s*$|\b(AND|OR)\s+(AND|OR)\b", RegexOptions.IgnoreCase))
            throw InvalidWhere("it starts or ends with AND/OR/NOT or repeats a logical operator.");

        var depth = 0;
        foreach (var character in code)
        {
            depth += character switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth < 0) break;
        }
        if (depth != 0)
            throw InvalidWhere("its parentheses are not balanced.");

        var unknown = ComparedIdentifier.Matches(code)
            .Cast<Match>()
            .Select(match => match.Groups["name"].Value)
            .Where(name => !WhereKeywords.Contains(name) && !byName.ContainsKey(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException(
                $"The WHERE clause references field(s) that do not exist in {tableName}: {string.Join(", ", unknown)}. " +
                $"{SuggestFields(unknown, fields)}Call sap_get_table to see the full field list.",
                "where");
        }

        ArgumentException InvalidWhere(string reason) => new(
            $"The WHERE clause was rejected before calling SAP because {reason} " +
            "An invalid WHERE makes RFC_READ_TABLE short-dump on this system. Example: \"BUKRS = '1000' AND GJAHR >= '2024'\".",
            "where");
    }

    /// <summary>Replaces the contents of '...' and `...` literals with spaces.</summary>
    private static string StripLiterals(string text, out bool unterminated)
    {
        var builder = new StringBuilder(text.Length);
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (quote is null)
            {
                if (character is '\'' or '`')
                {
                    quote = character;
                    builder.Append(' ');
                }
                else
                {
                    builder.Append(character);
                }
                continue;
            }

            if (character == quote)
            {
                if (i + 1 < text.Length && text[i + 1] == quote)
                {
                    i++;
                    builder.Append("  ");
                    continue;
                }
                quote = null;
            }
            builder.Append(' ');
        }

        unterminated = quote is not null;
        return builder.ToString();
    }

    private static string SuggestFields(IReadOnlyList<string> unknown, IReadOnlyList<DdicField> fields)
    {
        var suggestions = unknown
            .SelectMany(name => fields.Where(field =>
                field.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf(field.Name, StringComparison.OrdinalIgnoreCase) >= 0 && field.Name.Length >= 3 ||
                (field.Description?.IndexOf(name, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0))
            .Select(field => field.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();

        if (suggestions.Count > 0)
            return $"Similar fields: {string.Join(", ", suggestions)}. ";

        return fields.Count <= 40
            ? $"Valid fields: {string.Join(", ", fields.Select(field => field.Name))}. "
            : $"First fields: {string.Join(", ", fields.Take(40).Select(field => field.Name))}, ... ";
    }
}
