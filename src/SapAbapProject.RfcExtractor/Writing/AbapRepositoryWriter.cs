using SapAbapProject.Core.Models;
using SapNwRfc.Exceptions;

namespace SapAbapProject.RfcExtractor.Writing;

/// <summary>
/// Executes repository writes over an <see cref="IRfcSession"/>. Every method expects
/// a request that already passed <see cref="RepositoryWriteRules"/>, runs inside the
/// extractor's connection lock, and is never retried. Before writing it checks the
/// state in SAP (TADIR entry in a local package, existence, helper availability),
/// because the RPY_* functions open dialogs, and therefore short-dump over RFC,
/// when those preconditions do not hold.
/// </summary>
internal sealed class AbapRepositoryWriter
{
    private const string SyntaxCheckFunction = "RFC_PROGRAM_CHECK_SYNTAX";
    private const string HelperReadme = "abap/ZMCP_HELPERS/README.md";

    private readonly IRfcSession _session;
    private readonly string _language;
    private readonly HashSet<string> _installedHelpers = new(StringComparer.OrdinalIgnoreCase);

    public AbapRepositoryWriter(IRfcSession session, string language)
    {
        _session = session;
        _language = language;
    }

    // ================================================================ syntax check

    /// <summary>Pure validation of a syntax-check request.</summary>
    public static SyntaxCheckPlan NormalizeSyntaxCheck(SyntaxCheckRequest request)
    {
        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        if (kind == "report")
            kind = "program";
        if (kind is not ("program" or "include" or "function_module" or "function_group"))
            throw new ArgumentException("kind must be 'program', 'include', 'function_module', or 'function_group'.");

        var name = SapRfcQuery.Identifier(request.Name, nameof(request.Name));
        if (kind == "function_group" && name.StartsWith("SAPL", StringComparison.Ordinal))
            name = name.Substring(4);

        IReadOnlyList<string>? lines = null;
        if (request.Source is not null)
        {
            if (kind == "function_group")
                throw new ArgumentException("A function group is checked as stored. To check candidate source, use kind 'include' with the include name (e.g. L<group>TOP) or kind 'function_module'.");

            var split = RepositoryWriteRules.SplitSource(request.Source);
            if (split.Count == 0)
                throw new ArgumentException("source is empty; omit it to check the stored source.");
            if (kind == "function_module")
                split = RepositoryWriteRules.ExtractFunctionBody(split, name);
            RepositoryWriteRules.ValidateLines(
                split,
                RepositoryWriteRules.ShortLineLength,
                $"Candidate source of {name} (RFC_PROGRAM_CHECK_SYNTAX accepts at most {RepositoryWriteRules.ShortLineLength} characters per line)");
            lines = split;
        }

        var mainProgram = string.IsNullOrWhiteSpace(request.MainProgram)
            ? null
            : SapRfcQuery.Identifier(request.MainProgram!, nameof(request.MainProgram));
        return new SyntaxCheckPlan(name, kind, lines, mainProgram);
    }

    public SyntaxCheckResult CheckSyntax(SyntaxCheckPlan plan)
    {
        var target = ResolveCheckTarget(plan.Kind, plan.Name, plan.MainProgram, plan.CandidateLines);
        return RunCheck(target, plan.Kind, plan.Name);
    }

    private CheckTarget ResolveCheckTarget(string kind, string name, string? mainProgram, IReadOnlyList<string>? candidate)
    {
        switch (kind)
        {
            case "program":
            {
                var subc = ReadProgramType(name)
                    ?? throw NotFound($"Program {name}");
                if (subc == "I")
                    throw new ArgumentException($"{name} is an include; use kind 'include'.");
                var lines = candidate ?? ReadSource(name);
                // The report is both the frame and the replaced source.
                return new CheckTarget(name, subc, lines, name, subc, lines, null);
            }
            case "include":
            {
                var subc = ReadProgramType(name)
                    ?? throw NotFound($"Include {name}");
                if (subc != "I")
                    throw new ArgumentException($"{name} is not an include (program type {subc}); use kind 'program'.");
                var main = mainProgram ?? FindMainProgram(name)
                    ?? throw new ArgumentException($"No main program uses include {name}. Pass mainProgram explicitly.");
                var mainSubc = ReadProgramType(main)
                    ?? throw NotFound($"Main program {main}");
                return new CheckTarget(main, mainSubc, ReadSource(main), name, "I", candidate ?? ReadSource(name), null);
            }
            case "function_module":
            {
                var function = ReadFunction(name) ?? throw NotFound($"Function module {name}");
                var stored = ReadSource(function.Include);
                var lines = stored;
                string? note = null;
                if (candidate is not null)
                {
                    var rebuilt = RepositoryWriteRules.RebuildFunctionInclude(stored, candidate, name);
                    lines = rebuilt.Lines;
                    note = $"Line numbers refer to include {function.Include}; the function body starts at line {rebuilt.BodyStartLine}.";
                }

                return new CheckTarget(function.MainProgram, "F", ReadSource(function.MainProgram), function.Include, "I", lines, note);
            }
            default:
            {
                var main = "SAPL" + name;
                if (ReadProgramType(main) is null)
                    throw NotFound($"Function group {name}");
                var top = "L" + name + "TOP";
                return new CheckTarget(main, "F", ReadSource(main), top, "I", ReadSource(top),
                    $"The whole function group was checked by replacing {top} with its stored source.");
            }
        }
    }

    private SyntaxCheckResult RunCheck(CheckTarget target, string kind, string name)
    {
        EnsureCheckable(target.MainLines, target.MainProgram);
        EnsureCheckable(target.CandidateLines, target.Include);

        var output = _session.Call(
            SyntaxCheckFunction,
            RepositoryRfcPayloads.SyntaxCheck(
                target.MainProgram,
                target.MainSubc,
                target.MainLines,
                target.Include,
                target.IncludeSubc,
                target.CandidateLines));
        var (errors, warnings) = RepositoryRfcPayloads.ParseSyntaxCheck(output);
        return new SyntaxCheckResult(errors.Count == 0, name, kind, target.MainProgram, target.Include, errors, warnings, target.Note);
    }

    private static void EnsureCheckable(IReadOnlyList<string> lines, string programName)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Length > RepositoryWriteRules.ShortLineLength)
            {
                throw new RepositoryWriteException(
                    $"{programName} cannot be syntax-checked over RFC: RFC_PROGRAM_CHECK_SYNTAX only accepts lines of up to " +
                    $"{RepositoryWriteRules.ShortLineLength} characters, and line {index + 1} is {lines[index].Length} characters long.");
            }
        }
    }

    // ================================================================ programs

    public RepositoryWriteResult CreateProgram(ProgramCreatePlan plan)
    {
        EnsurePackageExists(plan.Package);
        if (ReadProgramType(plan.Name) is { } existingType)
        {
            throw new ArgumentException(
                $"Program {plan.Name} already exists (program type {existingType}). Use sap_update_source to change it, or sap_delete_object first.");
        }

        _session.Call("RPY_PROGRAM_INSERT", RepositoryRfcPayloads.ProgramInsert(plan));

        var package = ReadTadirPackage("PROG", plan.Name);
        var active = IsActive(plan.Name);
        SyntaxCheckResult? check = null;
        var message = $"{(plan.Kind == "include" ? "Include" : "Report")} {plan.Name} was created in package {package ?? plan.Package}" +
                      (active ? " and is active." : " but is not active.");

        if (plan.Kind == "report")
        {
            try
            {
                check = RunCheck(new CheckTarget(plan.Name, "1", plan.Lines, plan.Name, "1", plan.Lines, null), "program", plan.Name);
                if (!check.Success)
                    message += $" The syntax check reports {check.Errors.Count} error(s); fix them with sap_update_source.";
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                message += $" The syntax check could not run: {Describe(ex)}";
            }
        }
        else
        {
            message += " Includes are checked within their main program: run sap_check_syntax with kind 'include' once a program includes it.";
        }

        if (package is null)
            message += " Warning: no TADIR entry was found for the new program; do not change it with these tools until that is fixed in SAP GUI.";

        return new RepositoryWriteResult(plan.Kind, plan.Name, "created", true, package ?? plan.Package, active, message, check);
    }

    public RepositoryWriteResult UpdateSource(SourceUpdatePlan plan)
    {
        string include;
        string title;
        string package;
        CheckTarget? checkTarget = null;
        string? checkSkippedReason = null;
        var changesFunctionGroup = false;
        string? note = null;
        IReadOnlyList<string> newLines = plan.Lines;

        switch (plan.Kind)
        {
            case "program":
            {
                var subc = ReadProgramType(plan.Name) ?? throw NotFound($"Program {plan.Name}");
                if (subc == "I")
                    throw new ArgumentException($"{plan.Name} is an include; use kind 'include'.");
                package = RequireLocalTadir("PROG", plan.Name, plan.Name);
                include = plan.Name;
                title = ReadProgramTitle(plan.Name) ?? plan.Name;
                checkTarget = new CheckTarget(plan.Name, subc, newLines, plan.Name, subc, newLines, null);
                break;
            }
            case "include":
            {
                var subc = ReadProgramType(plan.Name) ?? throw NotFound($"Include {plan.Name}");
                if (subc != "I")
                    throw new ArgumentException($"{plan.Name} is not an include (program type {subc}); use kind 'program'.");

                string? main;
                if (plan.FunctionGroup is not null)
                {
                    package = RequireLocalTadir("FUGR", plan.FunctionGroup, plan.Name);
                    main = "SAPL" + plan.FunctionGroup;
                    changesFunctionGroup = true;
                }
                else
                {
                    package = RequireLocalTadir("PROG", plan.Name, plan.Name);
                    main = plan.MainProgram ?? FindMainProgram(plan.Name);
                }

                include = plan.Name;
                title = ReadProgramTitle(plan.Name)
                        ?? (plan.FunctionGroup is not null ? FunctionTitleForInclude(plan.Name, main!) : null)
                        ?? plan.Name;

                if (main is null)
                {
                    checkSkippedReason = $"no main program uses include {plan.Name} (pass mainProgram to check it)";
                }
                else
                {
                    var mainSubc = ReadProgramType(main) ?? throw NotFound($"Main program {main}");
                    checkTarget = new CheckTarget(main, mainSubc, ReadSource(main), plan.Name, "I", newLines, null);
                }

                break;
            }
            default:
            {
                var function = ReadFunction(plan.Name) ?? throw NotFound($"Function module {plan.Name}");
                RepositoryWriteRules.EnsureNotHelperGroup(function.Group, plan.Name);
                package = RequireLocalTadir("FUGR", function.Group, plan.Name);
                var rebuilt = RepositoryWriteRules.RebuildFunctionInclude(ReadSource(function.Include), plan.Lines, plan.Name);
                RepositoryWriteRules.ValidateLines(rebuilt.Lines, RepositoryWriteRules.ExtendedLineLength, $"Include {function.Include}");
                newLines = rebuilt.Lines;
                include = function.Include;
                title = ReadFunctionShortText(plan.Name) ?? plan.Name;
                note = $"Line numbers refer to include {function.Include}; the function body starts at line {rebuilt.BodyStartLine}.";
                checkTarget = new CheckTarget(function.MainProgram, "F", ReadSource(function.MainProgram), include, "I", newLines, note);
                changesFunctionGroup = true;
                break;
            }
        }

        SyntaxCheckResult? check = null;
        if (checkTarget is not null)
        {
            try
            {
                check = RunCheck(checkTarget, plan.Kind, plan.Name);
            }
            catch (RepositoryWriteException ex)
            {
                checkSkippedReason = ex.Message;
            }
        }

        if (!plan.Force)
        {
            if (check is { Success: false })
            {
                return new RepositoryWriteResult(plan.Kind, plan.Name, "not_saved", false, package, null,
                    $"NOT saved: the syntax check found {check.Errors.Count} error(s) in the new source of {plan.Name}. " +
                    "Fix them and call again, or pass force=true to save anyway.", check);
            }

            if (check is null)
            {
                return new RepositoryWriteResult(plan.Kind, plan.Name, "not_saved", false, package, null,
                    $"NOT saved: the new source of {plan.Name} could not be syntax-checked ({checkSkippedReason}). " +
                    "Pass force=true to save it without a syntax check.");
            }
        }

        try
        {
            _session.Call("RPY_INCLUDE_UPDATE", RepositoryRfcPayloads.IncludeUpdate(include, title, newLines));
        }
        finally
        {
            if (changesFunctionGroup)
                _session.DropConnection();
        }

        var active = IsActive(include);
        var message = $"Source of {plan.Name} ({include}) was saved in package {package}" + (active ? " and is active." : " but is not active.");
        if (check is null)
            message += $" No syntax check was run ({checkSkippedReason}).";
        else if (!check.Success)
            message += $" Saved with force despite {check.Errors.Count} syntax error(s).";

        return new RepositoryWriteResult(plan.Kind, plan.Name, "updated", true, package, active, message, check,
            plan.Kind == "function_module" ? include : null);
    }

    // ================================================================ function groups and modules

    public RepositoryWriteResult CreateFunctionGroup(FunctionGroupCreateRequest request)
    {
        EnsurePackageExists(request.Package);
        if (FunctionGroupExists(request.Name) || ReadTadirPackage("FUGR", request.Name) is not null)
            throw new ArgumentException($"Function group {request.Name} already exists.");

        _session.Call("RS_FUNCTION_POOL_INSERT", RepositoryRfcPayloads.FunctionPoolInsert(request));

        var package = ReadTadirPackage("FUGR", request.Name);
        var active = IsActive("SAPL" + request.Name);
        var message = $"Function group {request.Name} was created in package {package ?? request.Package}" +
                      (active ? " and is active." : " but its main program is not active.");
        if (package is null)
            message += " Warning: no TADIR entry was found for it; function modules cannot be added until that is fixed in SAP GUI.";
        return new RepositoryWriteResult("function_group", request.Name, "created", true, package ?? request.Package, active, message);
    }

    public RepositoryWriteResult PutFunctionModule(FunctionModulePlan plan)
    {
        var definition = plan.Definition;
        if (!FunctionGroupExists(definition.FunctionGroup))
            throw NotFound($"Function group {definition.FunctionGroup}", "Create it with sap_create_function_group first.");
        var package = RequireLocalTadir("FUGR", definition.FunctionGroup, definition.Name);

        var existing = ReadFunction(definition.Name);
        var insert = RepositoryRfcPayloads.FunctionModuleInsert(definition, plan.Body);
        IReadOnlyDictionary<string, object?> output;
        string action;

        // The interface is about to change; the write holds the connection lock,
        // so nothing can re-cache the old one before the change lands.
        _session.ForgetFunction(definition.Name);

        if (existing is null)
        {
            try
            {
                output = _session.Call("RPY_FUNCTIONMODULE_INSERT", insert);
            }
            finally
            {
                _session.DropConnection();
            }

            action = "created";
        }
        else
        {
            if (!string.Equals(existing.Group, definition.FunctionGroup, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Function module {definition.Name} already exists in function group {existing.Group}, not {definition.FunctionGroup}. " +
                    "Delete it with sap_delete_object first if it should move.");
            }

            output = Replace(definition, insert);
            action = "replaced";
        }

        var include = RepositoryRfcPayloads.AsString(output, "FUNCTION_INCLUDE");
        if (include.Length == 0)
            include = ReadFunction(definition.Name)?.Include ?? string.Empty;
        bool? active = include.Length > 0 ? IsActive(include) : null;

        SyntaxCheckResult? check = null;
        var message = $"Function module {definition.Name} was {action} in function group {definition.FunctionGroup} (package {package})" +
                      (active == true ? " and is active." : active == false ? " but is not active." : ".");
        try
        {
            check = RunCheck(ResolveCheckTarget("function_group", definition.FunctionGroup, null, null), "function_group", definition.FunctionGroup);
            if (!check.Success)
                message += $" The function group now has {check.Errors.Count} syntax error(s); fix them with sap_update_source.";
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            message += $" The syntax check could not run: {Describe(ex)}";
        }

        return new RepositoryWriteResult("function_module", definition.Name, action, true, package, active, message, check,
            include.Length > 0 ? include : null);
    }

    /// <summary>
    /// There is no RFC to change a function module interface, so the module is
    /// deleted and inserted again. The previous definition is read first; if the
    /// insert fails, it is re-inserted.
    /// </summary>
    private IReadOnlyDictionary<string, object?> Replace(FunctionModuleDefinition definition, Dictionary<string, object?> insert)
    {
        EnsureHelperInstalled("Z_MCP_DELETE_FUNCTION");

        var previous = _session.Call("RPY_FUNCTIONMODULE_READ_NEW",
            new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["FUNCTIONNAME"] = definition.Name });
        var previousSource = RepositoryRfcPayloads.LinesOf(previous, "SOURCE");
        if (previousSource.Count == 0)
        {
            throw new RepositoryWriteException(
                $"Function module {definition.Name} was not changed: its current source could not be read (lines longer than 72 characters are only returned as NEW_SOURCE), so it could not be restored if the replacement failed.");
        }

        List<string> previousBody;
        try
        {
            previousBody = RepositoryWriteRules.ExtractFunctionBody(previousSource, definition.Name);
            RepositoryWriteRules.ValidateLines(previousBody, RepositoryWriteRules.ShortLineLength, "Current body");
        }
        catch (ArgumentException ex)
        {
            throw new RepositoryWriteException(
                $"Function module {definition.Name} was not changed: its current version could not be read in a form that can be restored if the replacement fails ({ex.Message}).");
        }

        var restore = RepositoryRfcPayloads.FunctionModuleReinsert(definition.Name, definition.FunctionGroup, previous, previousBody);

        try
        {
            CallHelper("Z_MCP_DELETE_FUNCTION", RepositoryRfcPayloads.Row(("IV_FUNCNAME", definition.Name)), definition.Name);

            try
            {
                return _session.Call("RPY_FUNCTIONMODULE_INSERT", insert);
            }
            catch (Exception insertError) when (insertError is not OperationCanceledException)
            {
                if (insertError is SapException sapException && SapErrorClassifier.IsConnectionLost(sapException))
                    _session.DropConnection();

                try
                {
                    _session.Call("RPY_FUNCTIONMODULE_INSERT", restore);
                }
                catch (Exception restoreError) when (restoreError is not OperationCanceledException)
                {
                    throw new RepositoryWriteException(
                        $"Replacing function module {definition.Name} failed and the previous version could NOT be restored; the function module is currently DELETED. " +
                        $"Insert error: {Describe(insertError)} Restore error: {Describe(restoreError)} " +
                        $"Previous body ({previousBody.Count} lines) for manual recovery:\n{string.Join("\n", previousBody)}",
                        innerException: insertError);
                }

                throw new RepositoryWriteException(
                    $"Replacing function module {definition.Name} failed, so the previous version was restored. Insert error: {Describe(insertError)}",
                    innerException: insertError);
            }
        }
        finally
        {
            _session.DropConnection();
        }
    }

    // ================================================================ delete

    public RepositoryWriteResult Delete(DeleteTarget target)
    {
        EnsureHelperInstalled(target.HelperFunction);

        string? package;
        if (target.Kind == "function_module")
        {
            var function = ReadFunction(target.Name) ?? throw NotFound($"Function module {target.Name}");
            RepositoryWriteRules.EnsureNotHelperGroup(function.Group, target.Name);
            package = ReadTadirPackage("FUGR", function.Group);
        }
        else
        {
            package = ReadTadirPackage(target.TadirObject!, target.Name);
        }

        if (package is not null && !RepositoryWriteRules.IsLocalPackage(package))
            throw NotLocal(target.Name, package);

        if (target.Kind is "table" or "structure" && ReadTableClass(target.Name) is { } tableClass)
        {
            var isStructure = tableClass == "INTTAB";
            if (isStructure != (target.Kind == "structure"))
                throw new ArgumentException($"{target.Name} is a {(isStructure ? "structure" : "table")} (TABCLASS {tableClass}); use objectType '{(isStructure ? "structure" : "table")}'.");
        }

        if (target.Kind == "table" && TableHasRows(target.Name))
        {
            throw new ArgumentException(
                $"Table {target.Name} contains data, so it was not deleted: deleting it would drop its rows. Empty it first or delete it in SAP GUI (SE11).");
        }

        if (target.Kind == "function_module")
            _session.ForgetFunction(target.Name);

        try
        {
            CallHelper(target.HelperFunction, RepositoryRfcPayloads.Delete(target), target.Name);
        }
        finally
        {
            if (target.DdicObject is not null)
                _session.ForgetDictionaryObject(target.Name);
            if (target.ChangesFunctionGroup || target.DdicObject is not null)
                _session.DropConnection();
        }

        return new RepositoryWriteResult(target.Kind, target.Name, "deleted", true, package, null,
            $"{target.Kind.Replace('_', ' ')} {target.Name} was deleted{(package is null ? string.Empty : $" from package {package}")}.");
    }

    // ================================================================ dictionary

    public RepositoryWriteResult PutDictionaryObject(DictionaryPutPlan plan)
    {
        EnsureHelperInstalled(plan.HelperFunction);
        EnsurePackageExists(plan.Package);

        var existingPackage = ReadTadirPackage(plan.TadirObject, plan.Name);
        if (existingPackage is not null && !RepositoryWriteRules.IsLocalPackage(existingPackage))
            throw NotLocal(plan.Name, existingPackage);

        if (plan.Kind == "structure" && ReadTableClass(plan.Name) is { } tableClass && tableClass != "INTTAB")
        {
            throw new ArgumentException(
                $"{plan.Name} exists as a {tableClass} table, not a structure. Only structures (INTTAB) can be written by this server.");
        }

        IReadOnlyDictionary<string, object?> output;
        try
        {
            output = CallHelper(plan.HelperFunction, plan.Parameters, plan.Name);
        }
        finally
        {
            // The session keeps the old runtime type loaded: reading a changed table
            // through it short-dumps (DDIC_TYPELENG_INCONSISTENT).
            _session.ForgetDictionaryObject(plan.Name);
            _session.DropConnection();
        }

        var activationRc = RepositoryRfcPayloads.AsInt(output, "EV_ACTIVATION_RC");
        var package = ReadTadirPackage(plan.TadirObject, plan.Name) ?? existingPackage ?? plan.Package;
        var action = existingPackage is null ? "created" : "changed";
        var message = $"{plan.Kind.Replace('_', ' ')} {plan.Name} was {action} in package {package} and activated" +
                      (activationRc == 4 ? " with warnings (activation return code 4; check the object in SE11)." : ".");
        return new RepositoryWriteResult(plan.Kind, plan.Name, action, true, package, true, message);
    }

    /// <summary>
    /// Transparent tables are backed by a database table, so an existing one may only
    /// grow: its current fields must be sent unchanged and in order, followed by new
    /// non-key fields. Anything else can need a table conversion (SE14) or lose data,
    /// and is refused before SAP is touched.
    /// </summary>
    public RepositoryWriteResult PutTable(DictionaryPutPlan plan)
    {
        var tableClass = ReadTableClass(plan.Name);
        if (tableClass is not null && tableClass != "TRANSP")
        {
            throw new ArgumentException(
                $"{plan.Name} exists as a {(tableClass == "INTTAB" ? "structure" : tableClass + " table")}, not a transparent table; it cannot be changed with sap_put_table.");
        }

        if (tableClass is not null)
        {
            var current = _session.ReadTable("DD03L", ["FIELDNAME", "POSITION", "KEYFLAG", "ROLLNAME"],
                    $"TABNAME = '{SapRfcQuery.Literal(plan.Name)}' AND AS4LOCAL = 'A'", 2000)
                .OrderBy(row => int.TryParse(Value(row, "POSITION"), out var position) ? position : int.MaxValue)
                .ToList();
            var requested = ((IEnumerable<object?>)plan.Parameters["IT_DD03P"]!).Cast<IReadOnlyDictionary<string, object?>>().ToList();
            const string onlyAppend =
                "An existing table can only get new non-key fields appended after its current fields (compare with sap_get_table); make other changes in SAP GUI (SE11/SE14).";

            if (requested.Count < current.Count)
                throw new ArgumentException($"Table {plan.Name} has {current.Count} fields but only {requested.Count} were given; fields cannot be removed. {onlyAppend}");

            for (var index = 0; index < requested.Count; index++)
            {
                var fieldName = RepositoryRfcPayloads.AsString(requested[index], "FIELDNAME");
                var isKey = RepositoryRfcPayloads.AsString(requested[index], "KEYFLAG") == "X";
                if (index >= current.Count)
                {
                    if (isKey)
                        throw new ArgumentException($"New field {fieldName} of existing table {plan.Name} cannot be a key field. {onlyAppend}");
                    continue;
                }

                var existing = current[index];
                if (!string.Equals(Value(existing, "FIELDNAME"), fieldName, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Value(existing, "ROLLNAME"), RepositoryRfcPayloads.AsString(requested[index], "ROLLNAME"), StringComparison.OrdinalIgnoreCase)
                    || (Value(existing, "KEYFLAG") == "X") != isKey)
                {
                    throw new ArgumentException(
                        $"Field {index + 1} of table {plan.Name} is {Value(existing, "FIELDNAME")} (data element '{Value(existing, "ROLLNAME")}', {(Value(existing, "KEYFLAG") == "X" ? "key" : "non-key")}) and cannot be changed, moved, or replaced. {onlyAppend}");
                }
            }
        }

        return PutDictionaryObject(plan);
    }

    private bool TableHasRows(string table)
    {
        var fields = _session.ReadTable("DD03L", ["FIELDNAME", "POSITION"],
                $"TABNAME = '{SapRfcQuery.Literal(table)}' AND AS4LOCAL = 'A' AND KEYFLAG = 'X'", 50)
            .Select(row => Value(row, "FIELDNAME"))
            .Where(field => field.Length > 0 && field[0] != '.')
            .ToList();
        // Not active (never created in the database) or unreadable definition: nothing to protect.
        return fields.Count > 0 && _session.ReadTable(table, [fields[0]], string.Empty, 1).Count > 0;
    }

    // ================================================================ SAP lookups

    private IReadOnlyDictionary<string, object?> CallHelper(string helper, IReadOnlyDictionary<string, object?> parameters, string objectName)
    {
        var output = _session.Call(helper, parameters);
        var subrc = RepositoryRfcPayloads.AsInt(output, "EV_SUBRC");
        if (subrc == 0)
            return output;

        var helperMessage = RepositoryRfcPayloads.AsString(output, "EV_MESSAGE");
        var reason = subrc switch
        {
            99 => "the name does not start with Z or Y",
            98 => "the object is not in a local package",
            97 => "the TADIR entry could not be created",
            96 => "the helper function group cannot modify itself",
            95 => "the object type is not supported",
            2 => "the object does not exist",
            40 => "activation failed; the object was saved but is NOT active (check it in SE11, or fix the definition and call again)",
            > 30 and < 40 => "the activation could not be run; the object was saved but is NOT active",
            _ => "the helper reported an error",
        };

        throw new RepositoryWriteException(
            $"{helper} failed for {objectName}: {reason} (EV_SUBRC {subrc}{(helperMessage.Length > 0 ? $", message: {helperMessage}" : string.Empty)}).",
            isNotFound: subrc == 2);
    }

    /// <summary>The ZMCP_HELPERS group is a local object that may be missing on a given system.</summary>
    private void EnsureHelperInstalled(string helper)
    {
        if (_installedHelpers.Contains(helper))
            return;

        var rows = _session.ReadTable("TFDIR", ["FUNCNAME", "FMODE"], $"FUNCNAME = '{SapRfcQuery.Literal(helper)}'", 1);
        if (rows.Count == 0 || Value(rows[0], "FMODE") != "R")
        {
            throw new RepositoryWriteException(
                $"The helper function module {helper} is not installed (or not remote-enabled) in this SAP system. " +
                $"Create function group {RepositoryWriteRules.HelperFunctionGroup} as described in {HelperReadme}; " +
                "creating programs, function groups, and function modules and updating source work without it.");
        }

        _installedHelpers.Add(helper);
    }

    private string RequireLocalTadir(string tadirObject, string tadirName, string displayName)
    {
        var package = ReadTadirPackage(tadirObject, tadirName);
        if (package is null)
        {
            throw new RepositoryWriteException(
                $"{displayName} has no TADIR entry ({tadirObject} {tadirName}), so it was not changed: SAP would ask for a package in a dialog, which short-dumps over RFC. " +
                "Assign it to a package in SAP GUI (SE80) or delete it with sap_delete_object and create it again.");
        }

        if (!RepositoryWriteRules.IsLocalPackage(package))
            throw NotLocal(displayName, package);
        return package;
    }

    private void EnsurePackageExists(string package)
    {
        if (_session.ReadTable("TDEVC", ["DEVCLASS"], $"DEVCLASS = '{SapRfcQuery.Literal(package)}'", 1).Count == 0)
            throw new ArgumentException($"Package {package} does not exist. Use $TMP or an existing local package (sap_list_packages with pattern '$*').");
    }

    private string? ReadTadirPackage(string tadirObject, string name)
    {
        var rows = _session.ReadTable("TADIR", ["DEVCLASS"],
            $"PGMID = 'R3TR' AND OBJECT = '{SapRfcQuery.Literal(tadirObject)}' AND OBJ_NAME = '{SapRfcQuery.Literal(name)}'", 1);
        return rows.Count == 0 ? null : Value(rows[0], "DEVCLASS") is { Length: > 0 } package ? package : null;
    }

    private string? ReadProgramType(string name)
    {
        var rows = _session.ReadTable("TRDIR", ["NAME", "SUBC"], $"NAME = '{SapRfcQuery.Literal(name)}'", 1);
        return rows.Count == 0 ? null : Value(rows[0], "SUBC");
    }

    /// <summary>Active when PROGDIR has an active version and no pending inactive one.</summary>
    private bool IsActive(string name)
    {
        var states = _session.ReadTable("PROGDIR", ["NAME", "STATE"], $"NAME = '{SapRfcQuery.Literal(name)}'", 5)
            .Select(row => Value(row, "STATE"))
            .ToList();
        return states.Contains("A") && !states.Contains("I");
    }

    private bool FunctionGroupExists(string group) =>
        _session.ReadTable("TLIBG", ["AREA"], $"AREA = '{SapRfcQuery.Literal(group)}'", 1).Count > 0;

    private string? ReadTableClass(string name)
    {
        var rows = _session.ReadTable("DD02L", ["TABNAME", "TABCLASS"], $"TABNAME = '{SapRfcQuery.Literal(name)}' AND AS4LOCAL = 'A'", 1);
        return rows.Count == 0 ? null : Value(rows[0], "TABCLASS");
    }

    private FunctionInfo? ReadFunction(string name)
    {
        var rows = _session.ReadTable("TFDIR", ["FUNCNAME", "PNAME", "INCLUDE"], $"FUNCNAME = '{SapRfcQuery.Literal(name)}'", 1);
        if (rows.Count == 0)
            return null;

        var mainProgram = Value(rows[0], "PNAME");
        if (!mainProgram.StartsWith("SAPL", StringComparison.Ordinal))
            throw new RepositoryWriteException($"Function module {name} has an unexpected main program '{mainProgram}'.");
        var group = mainProgram.Substring(4);
        return new FunctionInfo(name, group, mainProgram, $"L{group}U{Value(rows[0], "INCLUDE")}");
    }

    private string? FindMainProgram(string include)
    {
        var rows = _session.ReadTable("D010INC", ["MASTER", "INCLUDE"], $"INCLUDE = '{SapRfcQuery.Literal(include)}'", 1);
        return rows.Count == 0 ? null : Value(rows[0], "MASTER") is { Length: > 0 } master ? master : null;
    }

    private IReadOnlyList<string> ReadSource(string program) =>
        _session.ReadProgramSource(program) ?? throw NotFound($"Source of {program}");

    private string? ReadProgramTitle(string name) =>
        ReadText("TRDIRT", "TEXT", "SPRSL", $"NAME = '{SapRfcQuery.Literal(name)}'");

    private string? ReadFunctionShortText(string name) =>
        ReadText("TFTIT", "STEXT", "SPRAS", $"FUNCNAME = '{SapRfcQuery.Literal(name)}'");

    /// <summary>Function includes (L&lt;group&gt;Unn) have no title; RPY_INCLUDE_UPDATE gets the function short text instead.</summary>
    private string? FunctionTitleForInclude(string include, string mainProgram)
    {
        var suffix = include.Substring(include.Length - 2);
        if (include[include.Length - 3] != 'U')
            return null;
        var rows = _session.ReadTable("TFDIR", ["FUNCNAME"],
            $"PNAME = '{SapRfcQuery.Literal(mainProgram)}' AND INCLUDE = '{SapRfcQuery.Literal(suffix)}'", 1);
        return rows.Count == 0 ? null : ReadFunctionShortText(Value(rows[0], "FUNCNAME"));
    }

    private string? ReadText(string table, string textField, string languageField, string where)
    {
        var rows = _session.ReadTable(table, [textField], $"{where} AND {languageField} = '{SapRfcQuery.Literal(_language)}'", 1);
        if (rows.Count == 0)
            rows = _session.ReadTable(table, [textField], where, 1);
        return rows.Count == 0 ? null : Value(rows[0], textField) is { Length: > 0 } text ? text : null;
    }

    private static string Value(IReadOnlyDictionary<string, string> row, string key) =>
        row.TryGetValue(key, out var value) ? value.Trim() : string.Empty;

    private static RepositoryWriteException NotFound(string what, string? hint = null) =>
        new($"{what} was not found in this SAP system.{(hint is null ? string.Empty : " " + hint)}", isNotFound: true);

    private static RepositoryWriteException NotLocal(string name, string package) =>
        new($"{name} belongs to package {package}, which is not a local package. This server only changes objects in local packages ($*); use SAP GUI with a transport request instead.");

    /// <summary>Errors that may be reported in a result. A lost connection always propagates.</summary>
    private static bool IsRecoverable(Exception exception) =>
        exception is not OperationCanceledException &&
        (exception is not SapException sapException || !SapErrorClassifier.IsConnectionLost(sapException));

    private static string Describe(Exception exception)
    {
        if (exception is SapException sapException)
        {
            var key = SapErrorClassifier.GetAbapExceptionKey(sapException);
            return $"{sapException.ResultCode}{(key is null ? string.Empty : $" {key}")}: {sapException.Message.Trim()}";
        }

        return exception.Message;
    }

    private sealed record FunctionInfo(string Name, string Group, string MainProgram, string Include);

    private sealed record CheckTarget(
        string MainProgram,
        string MainSubc,
        IReadOnlyList<string> MainLines,
        string Include,
        string IncludeSubc,
        IReadOnlyList<string> CandidateLines,
        string? Note);
}

internal sealed record SyntaxCheckPlan(
    string Name,
    string Kind,
    IReadOnlyList<string>? CandidateLines,
    string? MainProgram);

/// <summary>A dictionary write through one of the Z_MCP_DDIC_PUT_* helpers.</summary>
internal sealed record DictionaryPutPlan(
    string Kind,
    string Name,
    string TadirObject,
    string HelperFunction,
    string Package,
    IReadOnlyDictionary<string, object?> Parameters);
