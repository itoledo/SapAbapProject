using SapAbapProject.Core.Models;
using SapAbapProject.RfcExtractor.Writing;

namespace SapAbapProject.RfcExtractor.Tests;

/// <summary>
/// Offline tests of the write flows against a fake SAP session: the preconditions
/// checked before any write call, and the rollback of a failed function module replace.
/// </summary>
public sealed class AbapRepositoryWriterTests
{
    private static readonly string[] FunctionInclude =
    [
        "FUNCTION z_demo.",
        "*\"----------------------------------------------------------------------",
        "*\"*\"Local Interface:",
        "*\"  IMPORTING",
        "*\"     VALUE(IV_X) TYPE  CHAR1",
        "*\"----------------------------------------------------------------------",
        "  ev_y = iv_x.",
        "ENDFUNCTION.",
    ];

    [Fact]
    public void UpdateSource_RefusesObjectWithoutTadirEntryBeforeWriting()
    {
        var session = new FakeRfcSession();
        session.Rows["TRDIR"] = [Row(("NAME", "ZDEMO"), ("SUBC", "1"))];
        var writer = new AbapRepositoryWriter(session, "E");

        var error = Assert.Throws<RepositoryWriteException>(() => writer.UpdateSource(
            RepositoryWriteRules.NormalizeSourceUpdate(new SourceUpdateRequest("ZDEMO", "program", "REPORT zdemo."))));

        Assert.Contains("no TADIR entry", error.Message);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void UpdateSource_RefusesObjectInTransportablePackage()
    {
        var session = new FakeRfcSession();
        session.Rows["TRDIR"] = [Row(("NAME", "ZDEMO"), ("SUBC", "1"))];
        session.Rows["TADIR"] = [Row(("DEVCLASS", "ZSALES"))];
        var writer = new AbapRepositoryWriter(session, "E");

        var error = Assert.Throws<RepositoryWriteException>(() => writer.UpdateSource(
            RepositoryWriteRules.NormalizeSourceUpdate(new SourceUpdateRequest("ZDEMO", "program", "REPORT zdemo."))));

        Assert.Contains("not a local package", error.Message);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void UpdateSource_DoesNotSaveWhenSyntaxCheckFailsUnlessForced()
    {
        var session = FunctionModuleSession();
        session.Responses["RFC_PROGRAM_CHECK_SYNTAX"] = _ => Output(
            ("ERROR_SUBRC", 4),
            ("ERROR_TABLE", new List<object?> { OutRow(("INCNAME", "LZFOOU01"), ("LINE", 7), ("COL", 2), ("MESSAGE", "EV_Z is unknown.")) }));
        var writer = new AbapRepositoryWriter(session, "E");
        var request = new SourceUpdateRequest("Z_DEMO", "function_module", "  ev_z = iv_x.");

        var refused = writer.UpdateSource(RepositoryWriteRules.NormalizeSourceUpdate(request));

        Assert.False(refused.Saved);
        Assert.Equal("not_saved", refused.Action);
        Assert.Equal(7, Assert.Single(refused.SyntaxCheck!.Errors).Line);
        Assert.DoesNotContain(session.Calls, call => call.Function == "RPY_INCLUDE_UPDATE");

        // The candidate was checked inside SAPLZFOO with the rebuilt include.
        var check = session.Calls.Single(call => call.Function == "RFC_PROGRAM_CHECK_SYNTAX").Parameters;
        Assert.Equal("SAPLZFOO", check["GLOBAL_PROGRAM"]);
        Assert.Contains("  ev_z = iv_x.", Lines(check["REPLACING_SOURCE"]));

        var forced = writer.UpdateSource(RepositoryWriteRules.NormalizeSourceUpdate(request with { Force = true }));
        Assert.True(forced.Saved);
        var update = session.Calls.Single(call => call.Function == "RPY_INCLUDE_UPDATE").Parameters;
        Assert.Equal("LZFOOU01", update["INCLUDE_NAME"]);
        Assert.Equal("Demo function", update["TITLE_STRING"]);
        Assert.Equal(FunctionInclude.Take(6).Append("  ev_z = iv_x.").Append("ENDFUNCTION."), Lines(update["SOURCE_EXTENDED"]));
        Assert.Equal(1, session.Drops);
    }

    [Fact]
    public void PutFunctionModule_RestoresPreviousVersionWhenInsertFails()
    {
        var session = FunctionModuleSession();
        session.Rows["TLIBG"] = [Row(("AREA", "ZFOO"))];
        session.Rows["TFDIR:Z_MCP_DELETE_FUNCTION"] = [Row(("FUNCNAME", "Z_MCP_DELETE_FUNCTION"), ("FMODE", "R"))];
        session.Responses["RPY_FUNCTIONMODULE_READ_NEW"] = _ => Output(
            ("SHORT_TEXT", "Demo function"),
            ("REMOTE_CALL", " "),
            ("SOURCE", RepositoryRfcPayloads.Lines(FunctionInclude)),
            ("IMPORT_PARAMETER", new List<object?> { OutRow(("PARAMETER", "IV_X"), ("TYP", "CHAR1")) }));
        session.Responses["Z_MCP_DELETE_FUNCTION"] = _ => Output(("EV_SUBRC", 0), ("EV_MESSAGE", ""));
        var inserts = 0;
        session.Responses["RPY_FUNCTIONMODULE_INSERT"] = _ =>
            ++inserts == 1 ? throw new InvalidOperationException("type ZUNKNOWN does not exist") : Output();
        var writer = new AbapRepositoryWriter(session, "E");

        var plan = RepositoryWriteRules.NormalizeFunctionModule(new FunctionModuleDefinition(
            "Z_DEMO", "ZFOO", "Demo function", false,
            [new FunctionModuleParameterDefinition("IV_X", "ZUNKNOWN")], [], [], [], [], "  CLEAR iv_x."));
        var error = Assert.Throws<RepositoryWriteException>(() => writer.PutFunctionModule(plan));

        Assert.Contains("previous version was restored", error.Message);
        Assert.Contains("ZUNKNOWN", error.Message);
        Assert.Equal(
            ["RPY_FUNCTIONMODULE_READ_NEW", "Z_MCP_DELETE_FUNCTION", "RPY_FUNCTIONMODULE_INSERT", "RPY_FUNCTIONMODULE_INSERT"],
            session.Calls.Select(call => call.Function));

        var restore = session.Calls.Last(call => call.Function == "RPY_FUNCTIONMODULE_INSERT").Parameters;
        Assert.Equal(["  ev_y = iv_x."], Lines(restore["SOURCE"]));
        Assert.Equal("CHAR1", ((Dictionary<string, object?>)Assert.Single((List<object?>)restore["IMPORT_PARAMETER"]!)!)["TYP"]);
        Assert.True(session.Drops >= 1);
        // The SDK caches the interface per process; it must be discarded on every put.
        Assert.Single(session.Forgotten);
    }

    [Fact]
    public void PutFunctionModule_ReportsWhenRestoreAlsoFails()
    {
        var session = FunctionModuleSession();
        session.Rows["TLIBG"] = [Row(("AREA", "ZFOO"))];
        session.Rows["TFDIR:Z_MCP_DELETE_FUNCTION"] = [Row(("FUNCNAME", "Z_MCP_DELETE_FUNCTION"), ("FMODE", "R"))];
        session.Responses["RPY_FUNCTIONMODULE_READ_NEW"] = _ => Output(("SOURCE", RepositoryRfcPayloads.Lines(FunctionInclude)));
        session.Responses["Z_MCP_DELETE_FUNCTION"] = _ => Output(("EV_SUBRC", 0));
        session.Responses["RPY_FUNCTIONMODULE_INSERT"] = _ => throw new InvalidOperationException("insert broken");
        var writer = new AbapRepositoryWriter(session, "E");

        var plan = RepositoryWriteRules.NormalizeFunctionModule(new FunctionModuleDefinition(
            "Z_DEMO", "ZFOO", "Demo", false, [], [], [], [], [], "  RETURN."));
        var error = Assert.Throws<RepositoryWriteException>(() => writer.PutFunctionModule(plan));

        Assert.Contains("could NOT be restored", error.Message);
        Assert.Contains("ev_y = iv_x.", error.Message);
    }

    [Fact]
    public void Delete_FailsClearlyWhenHelperIsMissing()
    {
        var session = new FakeRfcSession();
        var writer = new AbapRepositoryWriter(session, "E");

        var error = Assert.Throws<RepositoryWriteException>(() => writer.Delete(RepositoryWriteRules.NormalizeDelete("program", "ZDEMO")));

        Assert.Contains("abap/ZMCP_HELPERS/README.md", error.Message);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void Delete_MapsHelperReturnCodes()
    {
        var session = new FakeRfcSession();
        session.Rows["TFDIR:Z_MCP_DDIC_DELETE"] = [Row(("FUNCNAME", "Z_MCP_DDIC_DELETE"), ("FMODE", "R"))];
        session.Responses["Z_MCP_DDIC_DELETE"] = _ => Output(("EV_SUBRC", 2), ("EV_MESSAGE", "DOMA ZDOM not found"));
        var writer = new AbapRepositoryWriter(session, "E");

        var error = Assert.Throws<RepositoryWriteException>(() => writer.Delete(RepositoryWriteRules.NormalizeDelete("domain", "ZDOM")));

        Assert.True(error.IsNotFound);
        Assert.Contains("DOMA ZDOM not found", error.Message);
        Assert.Equal("DOMA", session.Calls.Single().Parameters["IV_OBJECT"]);
    }

    [Fact]
    public void PutDictionaryObject_ReportsActivationFailureAsError()
    {
        var session = new FakeRfcSession();
        session.Rows["TFDIR:Z_MCP_DDIC_PUT_DTEL"] = [Row(("FUNCNAME", "Z_MCP_DDIC_PUT_DTEL"), ("FMODE", "R"))];
        session.Rows["TDEVC"] = [Row(("DEVCLASS", "$TMP"))];
        session.Responses["Z_MCP_DDIC_PUT_DTEL"] = _ => Output(("EV_SUBRC", 40), ("EV_MESSAGE", "Activation failed"), ("EV_ACTIVATION_RC", 8));
        var writer = new AbapRepositoryWriter(session, "E");
        var parameters = RepositoryRfcPayloads.DataElementPut(new DataElementDefinition("ZDTEL", "X", "ZDOM", "S", "M", "L", "H"), "E");

        var error = Assert.Throws<RepositoryWriteException>(() => writer.PutDictionaryObject(
            new DictionaryPutPlan("data_element", "ZDTEL", "DTEL", "Z_MCP_DDIC_PUT_DTEL", "$TMP", parameters)));

        Assert.Contains("NOT active", error.Message);
    }

    private static DictionaryPutPlan TablePlan(params TableFieldDefinition[] fields) =>
        new("table", "ZTAB", "TABL", "Z_MCP_DDIC_PUT_TABLE", "$TMP",
            RepositoryRfcPayloads.TablePut(new TableDefinition("ZTAB", "Demo", fields), "E"));

    private static FakeRfcSession ExistingTableSession()
    {
        var session = new FakeRfcSession();
        session.Rows["TFDIR:Z_MCP_DDIC_PUT_TABLE"] = [Row(("FUNCNAME", "Z_MCP_DDIC_PUT_TABLE"), ("FMODE", "R"))];
        session.Rows["TFDIR:Z_MCP_DDIC_DELETE"] = [Row(("FUNCNAME", "Z_MCP_DDIC_DELETE"), ("FMODE", "R"))];
        session.Rows["TDEVC"] = [Row(("DEVCLASS", "$TMP"))];
        session.Rows["TADIR"] = [Row(("DEVCLASS", "$TMP"))];
        session.Rows["DD02L"] = [Row(("TABNAME", "ZTAB"), ("TABCLASS", "TRANSP"))];
        session.Rows["DD03L"] =
        [
            Row(("FIELDNAME", "VALUE"), ("POSITION", "0002"), ("KEYFLAG", ""), ("ROLLNAME", "CHAR10")),
            Row(("FIELDNAME", "ID"), ("POSITION", "0001"), ("KEYFLAG", "X"), ("ROLLNAME", "NUMC10")),
        ];
        session.Responses["Z_MCP_DDIC_PUT_TABLE"] = _ => Output(("EV_SUBRC", 0), ("EV_ACTIVATION_RC", 0));
        return session;
    }

    [Fact]
    public void PutTable_OnlyAppendsNonKeyFieldsToExistingTable()
    {
        var session = ExistingTableSession();
        var writer = new AbapRepositoryWriter(session, "E");
        var id = new TableFieldDefinition("ID", "NUMC10", IsKey: true);
        var value = new TableFieldDefinition("VALUE", "CHAR10");

        // Removed, retyped, reordered (via key), and new key fields are all refused before any call.
        Assert.Throws<ArgumentException>(() => writer.PutTable(TablePlan(id)));
        Assert.Throws<ArgumentException>(() => writer.PutTable(TablePlan(id, value with { DataElement = "CHAR20" })));
        Assert.Throws<ArgumentException>(() => writer.PutTable(TablePlan(id, new TableFieldDefinition("VALUE", "CHAR10", IsKey: true))));
        Assert.Throws<ArgumentException>(() => writer.PutTable(TablePlan(id, new TableFieldDefinition("OTHER", "CHAR10"), value)));
        Assert.Empty(session.Calls);

        var result = writer.PutTable(TablePlan(id, value, new TableFieldDefinition("EXTRA", "CHAR10")));

        Assert.Equal("changed", result.Action);
        Assert.Single(session.Calls);
        // The session and the cached field catalog still describe the old table.
        Assert.Equal(1, session.Drops);
        Assert.Contains("ZTAB", session.Forgotten);
    }

    [Fact]
    public void PutTable_RefusesStructure()
    {
        var session = ExistingTableSession();
        session.Rows["DD02L"] = [Row(("TABNAME", "ZTAB"), ("TABCLASS", "INTTAB"))];
        var writer = new AbapRepositoryWriter(session, "E");

        Assert.Throws<ArgumentException>(() => writer.PutTable(TablePlan(new TableFieldDefinition("ID", "NUMC10", IsKey: true))));
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void Delete_RefusesTableThatContainsData()
    {
        var session = ExistingTableSession();
        session.Rows["ZTAB"] = [Row(("ID", "0000000001"))];
        var writer = new AbapRepositoryWriter(session, "E");

        var error = Assert.Throws<ArgumentException>(() => writer.Delete(RepositoryWriteRules.NormalizeDelete("table", "ZTAB")));

        Assert.Contains("contains data", error.Message);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void CreateProgram_RefusesExistingProgram()
    {
        var session = new FakeRfcSession();
        session.Rows["TDEVC"] = [Row(("DEVCLASS", "$TMP"))];
        session.Rows["TRDIR"] = [Row(("NAME", "ZDEMO"), ("SUBC", "1"))];
        var writer = new AbapRepositoryWriter(session, "E");

        var error = Assert.Throws<ArgumentException>(() => writer.CreateProgram(
            RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO", "Demo", "REPORT zdemo."))));

        Assert.Contains("already exists", error.Message);
        Assert.Empty(session.Calls);
    }

    /// <summary>Z_DEMO in function group ZFOO (package $TMP) with include LZFOOU01.</summary>
    private static FakeRfcSession FunctionModuleSession()
    {
        var session = new FakeRfcSession();
        session.Rows["TFDIR"] = [Row(("FUNCNAME", "Z_DEMO"), ("PNAME", "SAPLZFOO"), ("INCLUDE", "01"))];
        session.Rows["TADIR"] = [Row(("DEVCLASS", "$TMP"))];
        session.Rows["TFTIT"] = [Row(("STEXT", "Demo function"))];
        session.Rows["PROGDIR"] = [Row(("NAME", "LZFOOU01"), ("STATE", "A"))];
        session.Rows["TRDIR"] = [Row(("NAME", "SAPLZFOO"), ("SUBC", "F"))];
        session.Sources["LZFOOU01"] = FunctionInclude;
        session.Sources["SAPLZFOO"] = ["  INCLUDE lzfootop.", "  INCLUDE lzfoouxx."];
        session.Sources["LZFOOTOP"] = ["FUNCTION-POOL zfoo."];
        session.Responses["RFC_PROGRAM_CHECK_SYNTAX"] = _ => Output(("ERROR_SUBRC", 0));
        session.Responses["RPY_INCLUDE_UPDATE"] = _ => Output();
        return session;
    }

    private static Dictionary<string, string> Row(params (string Key, object? Value)[] values) =>
        values.ToDictionary(pair => pair.Key, pair => Convert.ToString(pair.Value) ?? string.Empty, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, object?> OutRow(params (string Key, object? Value)[] values) =>
        RepositoryRfcPayloads.Row(values);

    private static Dictionary<string, object?> Output(params (string Key, object? Value)[] values) =>
        values.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

    private static List<string> Lines(object? value) =>
        ((IEnumerable<object?>)value!).Cast<Dictionary<string, object?>>().Select(row => (string)row["LINE"]!).ToList();

    private sealed class FakeRfcSession : IRfcSession
    {
        /// <summary>Rows per table; "TABLE:KEY" entries win when the WHERE clause mentions KEY.</summary>
        public Dictionary<string, IReadOnlyList<Dictionary<string, string>>> Rows { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<string>> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Func<IReadOnlyDictionary<string, object?>, IReadOnlyDictionary<string, object?>>> Responses { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Function, IReadOnlyDictionary<string, object?> Parameters)> Calls { get; } = [];
        public int Drops { get; private set; }

        public IReadOnlyDictionary<string, object?> Call(string functionName, IReadOnlyDictionary<string, object?> parameters)
        {
            Calls.Add((functionName, parameters));
            return Responses.TryGetValue(functionName, out var respond)
                ? respond(parameters)
                : throw new InvalidOperationException($"Unexpected call of {functionName}.");
        }

        public IReadOnlyList<IReadOnlyDictionary<string, string>> ReadTable(string table, IReadOnlyList<string> fields, string where, int maxRows)
        {
            foreach (var pair in Rows)
            {
                var separator = pair.Key.IndexOf(':');
                if (separator > 0 && pair.Key.Substring(0, separator) == table && where.Contains(pair.Key.Substring(separator + 1)))
                    return pair.Value;
            }

            return Rows.TryGetValue(table, out var rows) && !IsKeyedOnly(table, where) ? rows : [];
        }

        // Helper lookups (TFDIR for Z_MCP_*) must be configured explicitly.
        private bool IsKeyedOnly(string table, string where) =>
            table == "TFDIR" && where.Contains("Z_MCP_");

        public IReadOnlyList<string>? ReadProgramSource(string programName) =>
            Sources.TryGetValue(programName, out var lines) ? lines : null;

        public void DropConnection() => Drops++;

        public List<string> Forgotten { get; } = [];

        public void ForgetFunction(string functionName) => Forgotten.Add(functionName);

        public void ForgetDictionaryObject(string name) => Forgotten.Add(name);
    }
}
