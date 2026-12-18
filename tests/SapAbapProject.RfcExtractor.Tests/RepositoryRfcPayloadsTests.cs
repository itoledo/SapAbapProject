using SapAbapProject.Core.Models;
using SapAbapProject.RfcExtractor.Writing;

namespace SapAbapProject.RfcExtractor.Tests;

public sealed class RepositoryRfcPayloadsTests
{
    [Fact]
    public void ProgramInsert_SuppressesDialogsAndNeverSetsTemporary()
    {
        var plan = RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO", "Demo", "REPORT zdemo.\nWRITE 'x'.", "include"));
        var parameters = RepositoryRfcPayloads.ProgramInsert(plan);

        Assert.Equal("ZDEMO", parameters["PROGRAM_NAME"]);
        Assert.Equal("I", parameters["PROGRAM_TYPE"]);
        Assert.Equal("$TMP", parameters["DEVELOPMENT_CLASS"]);
        Assert.Equal("X", parameters["SUPPRESS_DIALOG"]);
        Assert.Equal("Demo", parameters["TITLE_STRING"]);
        Assert.False(parameters.ContainsKey("TEMPORARY"));
        Assert.Equal(["REPORT zdemo.", "WRITE 'x'."], Lines(parameters["SOURCE_EXTENDED"]));
    }

    [Fact]
    public void FunctionPoolInsert_PassesBlankSuppressCorrCheck()
    {
        var parameters = RepositoryRfcPayloads.FunctionPoolInsert(new FunctionGroupCreateRequest("ZFOO", "Demo", "$TMP"));
        Assert.Equal(" ", parameters["SUPPRESS_CORR_CHECK"]);
        Assert.Equal("ZFOO", parameters["FUNCTION_POOL"]);
        Assert.Equal("$TMP", parameters["DEVCLASS"]);
    }

    [Fact]
    public void FunctionModuleInsert_MapsInterfaceTables()
    {
        var plan = RepositoryWriteRules.NormalizeFunctionModule(new FunctionModuleDefinition(
            "Z_DEMO",
            "ZFOO",
            "Demo",
            RemoteEnabled: true,
            Importing:
            [
                new FunctionModuleParameterDefinition("IV_MATNR", "MATNR", Description: "Material"),
                new FunctionModuleParameterDefinition("IV_FLAG", "LIKE mara-kzkfg", DefaultValue: "'X'"),
            ],
            Exporting: [new FunctionModuleParameterDefinition("EV_TEXT", "STRING")],
            Changing: [],
            Tables: [new FunctionModuleParameterDefinition("ET_RETURN", "BAPIRET2", Optional: true)],
            Exceptions: ["NOT_FOUND"],
            Source: "  ev_text = iv_matnr."));

        var parameters = RepositoryRfcPayloads.FunctionModuleInsert(plan.Definition, plan.Body);

        Assert.Equal("R", parameters["REMOTE_CALL"]);
        Assert.Equal(" ", parameters["SUPPRESS_CORR_CHECK"]);
        Assert.False(parameters.ContainsKey("CHANGING_PARAMETER"));

        var imports = Rows(parameters["IMPORT_PARAMETER"]);
        Assert.Equal("MATNR", imports[0]["TYP"]);
        Assert.Equal("", imports[0]["DBFIELD"]);
        Assert.Equal("", imports[0]["OPTIONAL"]);
        Assert.Equal("", imports[0]["REFERENCE"]);
        Assert.Equal("MARA-KZKFG", imports[1]["DBFIELD"]);
        Assert.Equal("'X'", imports[1]["DEFAULT"]);
        Assert.Equal("X", imports[1]["OPTIONAL"]);

        var export = Assert.Single(Rows(parameters["EXPORT_PARAMETER"]));
        Assert.Equal("STRING", export["TYP"]);

        var table = Assert.Single(Rows(parameters["TABLES_PARAMETER"]));
        Assert.Equal("BAPIRET2", table["DBSTRUCT"]);
        Assert.Equal("X", table["OPTIONAL"]);

        Assert.Equal("NOT_FOUND", Assert.Single(Rows(parameters["EXCEPTION_LIST"]))["EXCEPTION"]);
        var docu = Assert.Single(Rows(parameters["PARAMETER_DOCU"]));
        Assert.Equal(("IV_MATNR", "P", "Material"), ((string)docu["PARAMETER"]!, (string)docu["KIND"]!, (string)docu["STEXT"]!));
        Assert.Equal(["  ev_text = iv_matnr."], Lines(parameters["SOURCE"]));
    }

    [Fact]
    public void FunctionModuleReinsert_CopiesPreviousInterfaceRows()
    {
        var previous = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHORT_TEXT"] = "Old",
            ["REMOTE_CALL"] = "R",
            ["IMPORT_PARAMETER"] = new List<object?> { Row(("PARAMETER", "IV_A"), ("TYP", "CHAR1"), ("REFERENCE", "")) },
            ["EXPORT_PARAMETER"] = new List<object?>(),
            ["DOCUMENTATION"] = new List<object?> { Row(("PARAMETER", "IV_A"), ("KIND", "P"), ("STEXT", "A"), ("INDEX", "000")) },
        };

        var parameters = RepositoryRfcPayloads.FunctionModuleReinsert("Z_DEMO", "ZFOO", previous, ["  x = 1."]);

        Assert.Equal("Old", parameters["SHORT_TEXT"]);
        Assert.Equal("R", parameters["REMOTE_CALL"]);
        Assert.Equal("CHAR1", Assert.Single(Rows(parameters["IMPORT_PARAMETER"]))["TYP"]);
        Assert.False(parameters.ContainsKey("EXPORT_PARAMETER"));
        Assert.Equal("A", Assert.Single(Rows(parameters["PARAMETER_DOCU"]))["STEXT"]);
    }

    [Fact]
    public void SyntaxCheck_UsesReplacingModeWithBothDirectoryEntries()
    {
        var parameters = RepositoryRfcPayloads.SyntaxCheck("SAPLZFOO", "F", ["INCLUDE lzfootop."], "LZFOOU01", "I", ["FUNCTION z_demo.", "ENDFUNCTION."]);

        Assert.Equal("SAPLZFOO", parameters["GLOBAL_PROGRAM"]);
        Assert.Equal("LZFOOU01", parameters["SOURCE_NAME"]);
        Assert.Equal("X", parameters["REPLACING"]);
        var source = Assert.IsType<Dictionary<string, object?>>(parameters["TRDIR_SOURCE_ENTRY"]);
        Assert.Equal(("LZFOOU01", "I", "X", "X"), ((string)source["NAME"]!, (string)source["SUBC"]!, (string)source["FIXPT"]!, (string)source["UCCHECK"]!));
        var frame = Assert.IsType<Dictionary<string, object?>>(parameters["TRDIR_RAHMEN_ENTRY"]);
        Assert.Equal(("SAPLZFOO", "F"), ((string)frame["NAME"]!, (string)frame["SUBC"]!));
        Assert.Equal(["INCLUDE lzfootop."], Lines(parameters["SOURCE"]));
        Assert.Equal(2, Lines(parameters["REPLACING_SOURCE"]).Count);
    }

    [Fact]
    public void ParseSyntaxCheck_ReadsTablesAndFallsBackToScalarError()
    {
        var output = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ERROR_SUBRC"] = 4,
            ["ERROR_TABLE"] = new List<object?> { Row(("INCNAME", "LZFOOU01"), ("LINE", 12), ("COL", 3), ("MESSAGE", "Field \"X\" is unknown.")) },
            ["WARNINGS_TABLE"] = new List<object?> { Row(("INCNAME", "LZFOOU01"), ("LINE", 2), ("COL", 1), ("MESSAGE", "Obsolete statement.")) },
        };
        var (errors, warnings) = RepositoryRfcPayloads.ParseSyntaxCheck(output);
        Assert.Equal(new SyntaxCheckMessage("LZFOOU01", 12, 3, "Field \"X\" is unknown."), Assert.Single(errors));
        Assert.Equal(2, Assert.Single(warnings).Line);

        var scalarOnly = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ERROR_SUBRC"] = 4,
            ["ERROR_MESSAGE"] = "Statement is not accessible.",
            ["ERROR_INCLUDE"] = "ZDEMO",
            ["ERROR_LINE"] = 7,
            ["ERROR_OFFSET"] = 0,
        };
        Assert.Equal(7, Assert.Single(RepositoryRfcPayloads.ParseSyntaxCheck(scalarOnly).Errors).Line);

        var clean = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["ERROR_SUBRC"] = 0 };
        Assert.Empty(RepositoryRfcPayloads.ParseSyntaxCheck(clean).Errors);
    }

    [Fact]
    public void DomainPut_MapsToDd01vAndDd07v()
    {
        var parameters = RepositoryRfcPayloads.DomainPut(
            new DomainDefinition("zdom", "Status", "char", 10, FixedValues: [new DomainFixedValue("A", null, "Active")]),
            "S");

        Assert.Equal("ZDOM", parameters["IV_NAME"]);
        Assert.Equal("$TMP", parameters["IV_DEVCLASS"]);
        Assert.Equal("X", parameters["IV_ACTIVATE"]);
        var dd01v = Assert.IsType<Dictionary<string, object?>>(parameters["IS_DD01V"]);
        Assert.Equal("CHAR", dd01v["DATATYPE"]);
        Assert.Equal("000010", dd01v["LENG"]);
        Assert.Equal("000010", dd01v["OUTPUTLEN"]);
        Assert.Equal("Status", dd01v["DDTEXT"]);
        Assert.Equal("S", dd01v["DDLANGUAGE"]);
        var value = Assert.Single(Rows(parameters["IT_DD07V"]));
        Assert.Equal("0001", value["VALPOS"]);
        Assert.Equal("A", value["DOMVALUE_L"]);
        Assert.Equal("Active", value["DDTEXT"]);

        Assert.Equal("000008", ((Dictionary<string, object?>)RepositoryRfcPayloads.DomainPut(new DomainDefinition("ZDAT", "Date", "DATS", 0), "E")["IS_DD01V"]!)["LENG"]);
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.DomainPut(new DomainDefinition("ZDOM", "X", "CHAR", 0), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.DomainPut(new DomainDefinition("ZDOM", "X", "VARCHAR", 10), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.DomainPut(new DomainDefinition("ZDOM", "X", "CHAR", 1, FixedValues: [new DomainFixedValue("AB", null, null)]), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.DomainPut(new DomainDefinition("MATNR", "X", "CHAR", 1), "E"));
    }

    [Fact]
    public void DataElementPut_MapsLabelsAndLengths()
    {
        var parameters = RepositoryRfcPayloads.DataElementPut(
            new DataElementDefinition("ZDTEL", "Status", "zdom", "Status", "Order status", "Order status", "Status"),
            "E");
        var dd04v = Assert.IsType<Dictionary<string, object?>>(parameters["IS_DD04V"]);
        Assert.Equal("ZDOM", dd04v["DOMNAME"]);
        Assert.Equal("Status", dd04v["SCRTEXT_S"]);
        Assert.Equal("Order status", dd04v["SCRTEXT_M"]);
        Assert.Equal("Status", dd04v["REPTEXT"]);
        Assert.Equal(("10", "10", "15", "20"), ((string)dd04v["HEADLEN"]!, (string)dd04v["SCRLEN1"]!, (string)dd04v["SCRLEN2"]!, (string)dd04v["SCRLEN3"]!));

        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.DataElementPut(
            new DataElementDefinition("ZDTEL", "Status", "ZDOM", "Much too long", "M", "L", "H"), "E"));
    }

    [Fact]
    public void StructureAndTableTypePut_UseProvenPayloads()
    {
        var structure = RepositoryRfcPayloads.StructurePut(
            new StructureDefinition("ZSTR", "Demo", [new StructureFieldDefinition("matnr", "MATNR"), new StructureFieldDefinition("STATUS", "ZDTEL")]),
            "E");
        var dd02v = Assert.IsType<Dictionary<string, object?>>(structure["IS_DD02V"]);
        Assert.Equal(("INTTAB", "1"), ((string)dd02v["TABCLASS"]!, (string)dd02v["EXCLASS"]!));
        var fields = Rows(structure["IT_DD03P"]);
        Assert.Equal(("MATNR", "0001", "MATNR", "E"), ((string)fields[0]["FIELDNAME"]!, (string)fields[0]["POSITION"]!, (string)fields[0]["ROLLNAME"]!, (string)fields[0]["COMPTYPE"]!));
        Assert.Equal("0002", fields[1]["POSITION"]);
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.StructurePut(new StructureDefinition("ZSTR", "Demo", []), "E"));

        var table = RepositoryRfcPayloads.TablePut(
            new TableDefinition("ztab", "Demo",
            [
                new TableFieldDefinition("MANDT", "MANDT", IsKey: true),
                new TableFieldDefinition("id", "NUMC10", IsKey: true),
                new TableFieldDefinition("AMOUNT", "WRBTR", ReferenceTable: "ZTAB", ReferenceField: "WAERS"),
                new TableFieldDefinition("WAERS", "WAERS"),
            ]), "E");
        var header = (Dictionary<string, object?>)table["IS_DD02V"]!;
        Assert.Equal("TRANSP", header["TABCLASS"]);
        Assert.Equal("X", header["CLIDEP"]);
        Assert.Equal("A", header["CONTFLAG"]);
        Assert.Equal("APPL0", ((Dictionary<string, object?>)table["IS_DD09L"]!)["TABART"]);
        var tableFields = ((List<object?>)table["IT_DD03P"]!).Cast<Dictionary<string, object?>>().ToList();
        Assert.Equal(["X", "X", "", ""], tableFields.Select(field => (string)field["KEYFLAG"]!));
        Assert.Equal("ID", tableFields[1]["FIELDNAME"]);
        Assert.Equal("WAERS", tableFields[2]["REFFIELD"]);

        // No key, key after non-key, half a reference, bad delivery class, name too long.
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.TablePut(
            new TableDefinition("ZTAB", "Demo", [new TableFieldDefinition("ID", "NUMC10")]), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.TablePut(
            new TableDefinition("ZTAB", "Demo",
                [new TableFieldDefinition("ID", "NUMC10", IsKey: true), new TableFieldDefinition("A", "CHAR10"), new TableFieldDefinition("B", "CHAR10", IsKey: true)]), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.TablePut(
            new TableDefinition("ZTAB", "Demo", [new TableFieldDefinition("ID", "NUMC10", IsKey: true, ReferenceTable: "ZTAB")]), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.TablePut(
            new TableDefinition("ZTAB", "Demo", [new TableFieldDefinition("ID", "NUMC10", IsKey: true)], DeliveryClass: "S"), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.TablePut(
            new TableDefinition("ZTAB_NAME_TOO_LONG", "Demo", [new TableFieldDefinition("ID", "NUMC10", IsKey: true)]), "E"));
        Assert.Throws<ArgumentException>(() => RepositoryRfcPayloads.StructurePut(
            new StructureDefinition("ZSTR", "Demo", [new StructureFieldDefinition("A", "X"), new StructureFieldDefinition("a", "Y")]), "E"));

        var tableType = RepositoryRfcPayloads.TableTypePut(new TableTypeDefinition("ZTT", "Demo", "zstr"), "E");
        var dd40v = Assert.IsType<Dictionary<string, object?>>(tableType["IS_DD40V"]);
        Assert.Equal("ZSTR", dd40v["ROWTYPE"]);
        Assert.Equal(("S", "STRU", "T", "D", "N"), ((string)dd40v["ROWKIND"]!, (string)dd40v["DATATYPE"]!, (string)dd40v["ACCESSMODE"]!, (string)dd40v["KEYDEF"]!, (string)dd40v["KEYKIND"]!));
    }

    [Fact]
    public void Delete_AddsObjectTypeOnlyForDictionaryHelper()
    {
        Assert.Equal("DTEL", RepositoryRfcPayloads.Delete(RepositoryWriteRules.NormalizeDelete("data_element", "ZDTEL"))["IV_OBJECT"]);
        var program = RepositoryRfcPayloads.Delete(RepositoryWriteRules.NormalizeDelete("program", "ZDEMO"));
        Assert.Equal("ZDEMO", program["IV_PROGRAM"]);
        Assert.False(program.ContainsKey("IV_OBJECT"));
    }

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] values) =>
        RepositoryRfcPayloads.Row(values);

    private static List<Dictionary<string, object?>> Rows(object? value) =>
        Assert.IsAssignableFrom<IEnumerable<object?>>(value).Cast<Dictionary<string, object?>>().ToList();

    private static List<string> Lines(object? value) =>
        Rows(value).Select(row => (string)row["LINE"]!).ToList();
}
