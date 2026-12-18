namespace SapAbapProject.Core.Models;

/// <summary>
/// Request for a syntax check. <see cref="Kind"/> is <c>program</c>, <c>include</c>,
/// <c>function_module</c>, or <c>function_group</c>. When <see cref="Source"/> is null
/// the stored source is checked; otherwise the candidate source replaces the stored
/// one for the check only (nothing is saved).
/// </summary>
public sealed record SyntaxCheckRequest(
    string Name,
    string Kind,
    string? Source = null,
    string? MainProgram = null);

public sealed record SyntaxCheckMessage(
    string? Include,
    int Line,
    int Column,
    string Message);

public sealed record SyntaxCheckResult(
    bool Success,
    string Name,
    string Kind,
    string MainProgram,
    string CheckedInclude,
    IReadOnlyList<SyntaxCheckMessage> Errors,
    IReadOnlyList<SyntaxCheckMessage> Warnings,
    string? Note);

/// <summary>Creates a report (<c>report</c>) or include (<c>include</c>).</summary>
public sealed record ProgramCreateRequest(
    string Name,
    string Title,
    string Source,
    string Kind = "report",
    string Package = "$TMP");

/// <summary>
/// Replaces the full source of a report (<c>program</c>), an include (<c>include</c>),
/// or the body of a function module (<c>function_module</c>).
/// </summary>
public sealed record SourceUpdateRequest(
    string Name,
    string Kind,
    string Source,
    bool Force = false,
    string? MainProgram = null);

public sealed record FunctionGroupCreateRequest(
    string Name,
    string ShortText,
    string Package = "$TMP");

/// <summary>
/// One function module parameter. <see cref="Type"/> is a type name (<c>TYPE</c>
/// semantics) or <c>LIKE x</c>; for TABLES parameters <c>STRUCTURE x</c> or <c>LIKE x</c>
/// selects the classic structure reference.
/// </summary>
public sealed record FunctionModuleParameterDefinition(
    string Name,
    string Type,
    bool Optional = false,
    string? DefaultValue = null,
    bool ByValue = true,
    string? Description = null);

public sealed record FunctionModuleDefinition(
    string Name,
    string FunctionGroup,
    string ShortText,
    bool RemoteEnabled,
    IReadOnlyList<FunctionModuleParameterDefinition> Importing,
    IReadOnlyList<FunctionModuleParameterDefinition> Exporting,
    IReadOnlyList<FunctionModuleParameterDefinition> Changing,
    IReadOnlyList<FunctionModuleParameterDefinition> Tables,
    IReadOnlyList<string> Exceptions,
    string Source);

public sealed record DomainDefinition(
    string Name,
    string Description,
    string DataType,
    int Length,
    int Decimals = 0,
    int? OutputLength = null,
    bool Lowercase = false,
    IReadOnlyList<DomainFixedValue>? FixedValues = null,
    string Package = "$TMP");

public sealed record DataElementDefinition(
    string Name,
    string Description,
    string Domain,
    string ShortLabel,
    string MediumLabel,
    string LongLabel,
    string HeadingLabel,
    string Package = "$TMP");

public sealed record StructureFieldDefinition(string Name, string DataElement);

public sealed record StructureDefinition(
    string Name,
    string Description,
    IReadOnlyList<StructureFieldDefinition> Fields,
    string Package = "$TMP");

/// <summary>
/// One field of a transparent table. Currency and quantity fields need
/// <see cref="ReferenceTable"/> / <see cref="ReferenceField"/> (the currency or unit field).
/// </summary>
public sealed record TableFieldDefinition(
    string Name,
    string DataElement,
    bool IsKey = false,
    string? ReferenceTable = null,
    string? ReferenceField = null);

/// <summary>
/// A transparent table. Key fields come first. An existing table can only grow:
/// its current fields must be repeated unchanged, followed by new non-key fields.
/// </summary>
public sealed record TableDefinition(
    string Name,
    string Description,
    IReadOnlyList<TableFieldDefinition> Fields,
    string DeliveryClass = "A",
    string DataClass = "APPL0",
    string SizeCategory = "0",
    string Package = "$TMP");

public sealed record TableTypeDefinition(
    string Name,
    string Description,
    string RowType,
    string Package = "$TMP");

/// <summary>
/// Outcome of a repository write. <see cref="Saved"/> is false when the write was
/// refused (for example because of syntax errors without <c>force</c>).
/// </summary>
public sealed record RepositoryWriteResult(
    string ObjectType,
    string Name,
    string Action,
    bool Saved,
    string? Package,
    bool? Active,
    string Message,
    SyntaxCheckResult? SyntaxCheck = null,
    string? FunctionInclude = null);
