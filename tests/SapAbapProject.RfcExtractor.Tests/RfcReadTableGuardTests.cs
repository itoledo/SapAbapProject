using SapAbapProject.RfcExtractor.Extractors;

namespace SapAbapProject.RfcExtractor.Tests;

public sealed class RfcReadTableGuardTests
{
    private static readonly IReadOnlyList<DdicField> Ekko =
    [
        new("MANDT", 'C', "CLNT", 3, "Client"),
        new("EBELN", 'C', "CHAR", 10, "Purchasing Document Number"),
        new("BUKRS", 'C', "CHAR", 4, "Company Code"),
        new("BEDAT", 'D', "DATS", 8, "Purchasing Document Date"),
        new("FRGKE", 'C', "CHAR", 1, "Release Indicator"),
        new("TEXT", 'C', "CHAR", 480, "Wide text"),
        new("NOTE", 'g', "STRG", 0, "String note"),
    ];

    [Fact]
    public void Validate_AcceptsKnownFieldsAndValidWhere()
    {
        RfcReadTableGuard.Validate(
            "EKKO",
            Ekko,
            ["EBELN", "BUKRS", "bedat"],
            "EBELN = '4500000012' AND ( BEDAT >= '20240101' OR frgke IN ('A', 'B') ) AND BUKRS LIKE '1%'");
    }

    [Fact]
    public void Validate_RejectsUnknownFieldWithSuggestion()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            RfcReadTableGuard.Validate("EKKO", Ekko, ["EBELNR"], null));

        Assert.Equal("fields", error.ParamName);
        Assert.Contains("EBELNR", error.Message);
        Assert.Contains("EBELN", error.Message);
    }

    [Fact]
    public void Validate_RejectsRowsWiderThan512Characters()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            RfcReadTableGuard.Validate("EKKO", Ekko, ["EBELN", "TEXT", "BUKRS", "TEXT"], null));

        Assert.Contains("DATA_BUFFER_EXCEEDED", error.Message);
        Assert.Contains("TEXT (480)", error.Message);
    }

    [Fact]
    public void Validate_RejectsImplicitStringFieldsWhenNoFieldsGiven()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            RfcReadTableGuard.Validate("EKKO", Ekko, [], null));

        Assert.Contains("NOTE (STRG)", error.Message);
        Assert.Contains("No fields were specified", error.Message);
    }

    [Theory]
    [InlineData("EBELN = \"4500000012\"", "double quotes")]
    [InlineData("EBELN == '4500000012'", "'=='")]
    [InlineData("EBELN = '4500000012", "unterminated")]
    [InlineData("( EBELN = '1'", "parentheses")]
    [InlineData("WHERE EBELN = '1'", "without SELECT, WHERE")]
    [InlineData("EBELN = '1' ORDER BY EBELN", "ORDER BY")]
    [InlineData("EBELN = '1' AND", "starts or ends")]
    [InlineData("OR EBELN = '1'", "starts or ends")]
    [InlineData("EBELN = '1' AND OR BUKRS = '2'", "repeats")]
    public void Validate_RejectsMalformedWhere(string where, string expectedFragment)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            RfcReadTableGuard.Validate("EKKO", Ekko, ["EBELN"], where));

        Assert.Equal("where", error.ParamName);
        Assert.Contains(expectedFragment, error.Message);
    }

    [Fact]
    public void Validate_RejectsUnknownFieldInWhere()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            RfcReadTableGuard.Validate("EKKO", Ekko, ["EBELN"], "LIFNR = '0000100000' AND EBELN <> ''"));

        Assert.Equal("where", error.ParamName);
        Assert.Contains("LIFNR", error.Message);
        Assert.Contains("do not exist in EKKO: LIFNR.", error.Message);
    }

    [Fact]
    public void Validate_IgnoresKeywordsAndTextInsideLiterals()
    {
        RfcReadTableGuard.Validate(
            "EKKO",
            Ekko,
            ["EBELN"],
            "EBELN = 'X = Y AND Z' AND FRGKE NOT IN ('A') AND BUKRS IS NOT NULL AND EBELN <> 'O''BRIEN'");
    }

    [Fact]
    public void Validate_SkipsChecksWhenCatalogIsUnavailable()
    {
        RfcReadTableGuard.Validate("ZANY", [], ["WHATEVER"], "ANY_FIELD = '1'");
    }
}
