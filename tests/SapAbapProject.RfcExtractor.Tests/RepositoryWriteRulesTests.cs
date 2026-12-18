using SapAbapProject.Core.Models;
using SapAbapProject.RfcExtractor.Writing;

namespace SapAbapProject.RfcExtractor.Tests;

public sealed class RepositoryWriteRulesTests
{
    [Theory]
    [InlineData("zmy_report", "ZMY_REPORT")]
    [InlineData(" Y_TEST ", "Y_TEST")]
    public void CustomerName_NormalizesZAndYNames(string input, string expected) =>
        Assert.Equal(expected, RepositoryWriteRules.CustomerName(input, "Program", 30));

    [Theory]
    [InlineData("SAPMV45A", "not a customer object")]
    [InlineData("", "required")]
    [InlineData("Z-BAD", "letters, digits, and underscores")]
    [InlineData("/ABC/ZPROG", "not a customer object")]
    [InlineData("ZABCDEFGHIJKLMNOPQRSTUVWXYZ12345", "longer than 30")]
    public void CustomerName_RejectsInvalidNames(string input, string expectedMessage) =>
        Assert.Contains(expectedMessage, Assert.Throws<ArgumentException>(() => RepositoryWriteRules.CustomerName(input, "Program", 30)).Message);

    [Fact]
    public void IncludeName_RecognizesFunctionGroupIncludes()
    {
        var functionInclude = RepositoryWriteRules.IncludeName("lzfoou01");
        Assert.Equal("LZFOOU01", functionInclude.Name);
        Assert.Equal("ZFOO", functionInclude.FunctionGroup);
        Assert.Equal("ZFOO", RepositoryWriteRules.IncludeName("LZFOOTOP").FunctionGroup);
        var customerInclude = RepositoryWriteRules.IncludeName("ZFOO_F01");
        Assert.Equal("ZFOO_F01", customerInclude.Name);
        Assert.Null(customerInclude.FunctionGroup);
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.IncludeName("LSVIMTOP"));
    }

    [Fact]
    public void LocalPackage_DefaultsToTmpAndRejectsTransportablePackages()
    {
        Assert.Equal("$TMP", RepositoryWriteRules.LocalPackage(null));
        Assert.Equal("$TMP", RepositoryWriteRules.LocalPackage("  "));
        Assert.Equal("$ZDEV", RepositoryWriteRules.LocalPackage("$zdev"));
        Assert.Contains("not a local package", Assert.Throws<ArgumentException>(() => RepositoryWriteRules.LocalPackage("ZPACKAGE")).Message);
    }

    [Fact]
    public void HelperGroupObjectsAreProtected()
    {
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.EnsureNotHelperProgram("LZMCP_HELPERSUXX"));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.EnsureNotHelperProgram("ZMCP_HELPERS_F01"));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.EnsureNotHelperGroup("ZMCP_HELPERS", "Z_MCP_X"));
        RepositoryWriteRules.EnsureNotHelperProgram("ZOTHER");
    }

    [Fact]
    public void SplitSource_HandlesLineBreaksAndTrailingBlanks()
    {
        var lines = RepositoryWriteRules.SplitSource("REPORT zx.  \r\nWRITE 'a'.\rWRITE 'b'.\n");
        Assert.Equal(["REPORT zx.", "WRITE 'a'.", "WRITE 'b'."], lines);
    }

    [Fact]
    public void ValidateLines_RejectsLongLinesAndTabsWithoutTruncating()
    {
        var lines = new[] { "OK.", new string('X', 73), "\tWRITE 'x'." };
        var longError = Assert.Throws<ArgumentException>(() => RepositoryWriteRules.ValidateLines(lines, 72, "Body"));
        Assert.Contains("line(s) 2", longError.Message);
        Assert.Contains("72", longError.Message);

        var tabError = Assert.Throws<ArgumentException>(() => RepositoryWriteRules.ValidateLines(["OK.", "\tWRITE 'x'."], 72, "Body"));
        Assert.Contains("tab", tabError.Message);

        RepositoryWriteRules.ValidateLines(lines.Take(1).Append(new string('X', 255)).ToArray(), 255, "Source");
    }

    private static readonly string[] StoredInclude =
    [
        "FUNCTION z_demo.",
        "*\"----------------------------------------------------------------------",
        "*\"*\"Local Interface:",
        "*\"  IMPORTING",
        "*\"     VALUE(IV_X) TYPE  CHAR1",
        "*\"----------------------------------------------------------------------",
        "  ev_y = iv_x.",
        "ENDFUNCTION.",
        "* trailing comment",
    ];

    [Fact]
    public void RebuildFunctionInclude_KeepsFunctionLineInterfaceCommentAndEndfunction()
    {
        var rebuilt = RepositoryWriteRules.RebuildFunctionInclude(StoredInclude, ["  CLEAR ev_y.", "  ev_y = 'X'."], "Z_DEMO");

        Assert.Equal(7, rebuilt.BodyStartLine);
        Assert.Equal(
            StoredInclude.Take(6).Concat(["  CLEAR ev_y.", "  ev_y = 'X'."]).Concat(StoredInclude.Skip(7)),
            rebuilt.Lines);
    }

    [Fact]
    public void RebuildFunctionInclude_RefusesForeignOrBrokenIncludes()
    {
        Assert.Throws<RepositoryWriteException>(() => RepositoryWriteRules.RebuildFunctionInclude(StoredInclude, ["x."], "Z_OTHER"));
        Assert.Throws<RepositoryWriteException>(() => RepositoryWriteRules.RebuildFunctionInclude(["  x = 1."], ["x."], "Z_DEMO"));
    }

    [Fact]
    public void ExtractFunctionBody_AcceptsBodyOrCompleteFunction()
    {
        Assert.Equal(["  x = 1."], RepositoryWriteRules.ExtractFunctionBody(["  x = 1."], "Z_DEMO"));
        Assert.Equal(["  ev_y = iv_x."], RepositoryWriteRules.ExtractFunctionBody(StoredInclude, "Z_DEMO"));
        Assert.Contains("FUNCTION Z_DEMO", Assert.Throws<ArgumentException>(() => RepositoryWriteRules.ExtractFunctionBody(StoredInclude, "Z_OTHER")).Message);
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.ExtractFunctionBody(["  x = 1.", "ENDFUNCTION."], "Z_DEMO"));
    }

    [Fact]
    public void NormalizeProgramCreate_ValidatesBeforeSap()
    {
        var plan = RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("zdemo", " Demo ", "REPORT zdemo.\nWRITE 'x'."));
        Assert.Equal("ZDEMO", plan.Name);
        Assert.Equal("1", plan.ProgramType);
        Assert.Equal("$TMP", plan.Package);
        Assert.Equal("Demo", plan.Title);

        var include = RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO_F01", "Forms", "FORM x. ENDFORM.", "include", "$ZDEV"));
        Assert.Equal("I", include.ProgramType);

        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO", "", "REPORT zdemo.")));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO", "T", "")));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO", "T", "REPORT x.", "class")));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("LZFOOF01", "T", "FORM x. ENDFORM.", "include")));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeProgramCreate(new ProgramCreateRequest("ZDEMO", "T", "REPORT x.", Package: "SAPPKG")));
    }

    [Fact]
    public void NormalizeSourceUpdate_StripsFunctionFrameAndKeepsFunctionGroupOfInclude()
    {
        var function = RepositoryWriteRules.NormalizeSourceUpdate(new SourceUpdateRequest("z_demo", "function_module", string.Join("\n", StoredInclude)));
        Assert.Equal(["  ev_y = iv_x."], function.Lines);

        var include = RepositoryWriteRules.NormalizeSourceUpdate(new SourceUpdateRequest("LZFOOF01", "include", "FORM x.\nENDFORM."));
        Assert.Equal("ZFOO", include.FunctionGroup);

        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeSourceUpdate(new SourceUpdateRequest("ZDEMO", "class", "x.")));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeSourceUpdate(new SourceUpdateRequest("LZMCP_HELPERSF01", "include", "x.")));
    }

    [Fact]
    public void NormalizeFunctionModule_RejectsReferenceParametersOnRemoteModules()
    {
        var definition = Definition(remote: true, importing: [new FunctionModuleParameterDefinition("IV_X", "CHAR1", ByValue: false)]);
        var error = Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeFunctionModule(definition));
        Assert.Contains("by value", error.Message);

        // Non-remote modules may pass by reference.
        RepositoryWriteRules.NormalizeFunctionModule(definition with { RemoteEnabled = false });
    }

    [Fact]
    public void NormalizeFunctionModule_ValidatesInterfaceAndBody()
    {
        Assert.Contains("more than once", Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeFunctionModule(Definition(
            importing: [new FunctionModuleParameterDefinition("IV_X", "CHAR1")],
            exporting: [new FunctionModuleParameterDefinition("iv_x", "CHAR1")]))).Message);

        Assert.Contains("default", Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeFunctionModule(Definition(
            exporting: [new FunctionModuleParameterDefinition("EV_X", "CHAR1", DefaultValue: "'X'")]))).Message);

        Assert.Contains("72", Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeFunctionModule(Definition(
            source: "  ev_x = '" + new string('A', 70) + "'."))).Message);

        Assert.Contains("REF TO", Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeFunctionModule(Definition(
            importing: [new FunctionModuleParameterDefinition("IO_X", "TYPE REF TO cl_abap_typedescr")]))).Message);

        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeFunctionModule(Definition() with { FunctionGroup = "ZMCP_HELPERS" }));

        var plan = RepositoryWriteRules.NormalizeFunctionModule(Definition(
            importing: [new FunctionModuleParameterDefinition("iv_flag", "char1", DefaultValue: "'X'")]));
        var parameter = Assert.Single(plan.Definition.Importing);
        Assert.Equal("IV_FLAG", parameter.Name);
        Assert.True(parameter.Optional);
        Assert.Equal(["  ev_x = iv_flag."], plan.Body);
    }

    [Theory]
    [InlineData("MATNR", false, "MATNR", "")]
    [InlineData("TYPE bapiret2_t", false, "BAPIRET2_T", "")]
    [InlineData("LIKE mara-matnr", false, "", "MARA-MATNR")]
    [InlineData("BAPIRET2", true, "", "BAPIRET2")]
    [InlineData("STRUCTURE bapiret2", true, "", "BAPIRET2")]
    [InlineData("TYPE bapiret2_t", true, "BAPIRET2_T", "")]
    public void ParseParameterType_MapsTypeLikeAndStructure(string type, bool tables, string typ, string like) =>
        Assert.Equal((typ, like), RepositoryWriteRules.ParseParameterType(type, tables, "parameter"));

    [Fact]
    public void NormalizeDelete_MapsObjectTypesToHelpers()
    {
        var domain = RepositoryWriteRules.NormalizeDelete("domain", "zdom");
        Assert.Equal("Z_MCP_DDIC_DELETE", domain.HelperFunction);
        Assert.Equal("DOMA", domain.DdicObject);
        Assert.Equal("ZDOM", domain.Name);

        var group = RepositoryWriteRules.NormalizeDelete("function_group", "ZFOO");
        Assert.Equal("Z_MCP_DELETE_FUNCTION_GROUP", group.HelperFunction);
        Assert.True(group.ChangesFunctionGroup);

        Assert.Equal("Z_MCP_DELETE_PROGRAM", RepositoryWriteRules.NormalizeDelete("include", "ZFOO_F01").HelperFunction);
        Assert.Equal("Z_MCP_DELETE_FUNCTION", RepositoryWriteRules.NormalizeDelete("function_module", "Z_FOO").HelperFunction);
        Assert.Equal("TABL", RepositoryWriteRules.NormalizeDelete("structure", "ZSTR").DdicObject);

        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeDelete("class", "ZCL_X"));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeDelete("program", "RSPARAM"));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeDelete("function_group", "ZMCP_HELPERS"));
        Assert.Throws<ArgumentException>(() => RepositoryWriteRules.NormalizeDelete("include", "LZFOOF01"));
    }

    [Fact]
    public void NormalizeSyntaxCheck_ValidatesKindAndCandidateLines()
    {
        var plan = AbapRepositoryWriter.NormalizeSyntaxCheck(new SyntaxCheckRequest("SAPLZFOO", "function_group"));
        Assert.Equal("ZFOO", plan.Name);
        Assert.Null(plan.CandidateLines);

        var function = AbapRepositoryWriter.NormalizeSyntaxCheck(new SyntaxCheckRequest("Z_DEMO", "function_module", string.Join("\n", StoredInclude)));
        Assert.Equal(["  ev_y = iv_x."], function.CandidateLines);

        // Standard objects may be checked (read-only).
        Assert.Equal("RSPARAM", AbapRepositoryWriter.NormalizeSyntaxCheck(new SyntaxCheckRequest("rsparam", "program")).Name);

        Assert.Throws<ArgumentException>(() => AbapRepositoryWriter.NormalizeSyntaxCheck(new SyntaxCheckRequest("ZX", "class")));
        Assert.Throws<ArgumentException>(() => AbapRepositoryWriter.NormalizeSyntaxCheck(new SyntaxCheckRequest("ZFOO", "function_group", "x.")));
        Assert.Throws<ArgumentException>(() => AbapRepositoryWriter.NormalizeSyntaxCheck(new SyntaxCheckRequest("ZX", "program", new string('A', 73))));
    }

    private static FunctionModuleDefinition Definition(
        bool remote = false,
        FunctionModuleParameterDefinition[]? importing = null,
        FunctionModuleParameterDefinition[]? exporting = null,
        string source = "  ev_x = iv_flag.") =>
        new("Z_DEMO", "ZFOO", "Demo", remote, importing ?? [], exporting ?? [], [], [], [], source);
}
