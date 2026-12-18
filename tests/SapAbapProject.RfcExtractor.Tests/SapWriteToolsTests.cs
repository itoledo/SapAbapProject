using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using NSubstitute;
using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;
using SapAbapProject.McpServer;
using SapAbapProject.RfcExtractor.Writing;

namespace SapAbapProject.RfcExtractor.Tests;

public sealed class SapWriteToolsTests
{
    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    public void ParseAllowWrite_AcceptsOnlyOneOrTrue(string? value, bool expected) =>
        Assert.Equal(expected, SapMcpConfiguration.ParseAllowWrite(value));

    [Fact]
    public void WriteToolsAreHiddenUnlessWritesAreAllowed()
    {
        var readOnly = RegisteredToolNames(allowWrite: false);
        Assert.Contains("sap_check_syntax", readOnly);
        Assert.Contains("sap_execute_rfc", readOnly);
        Assert.DoesNotContain(readOnly, SapWriteTools.ToolNames.Contains);

        var writable = RegisteredToolNames(allowWrite: true);
        Assert.All(SapWriteTools.ToolNames, name => Assert.Contains(name, writable));
        Assert.Contains("sap_execute_rfc", writable);
    }

    [Fact]
    public async Task PutFunctionModule_MapsFriendlyParameters()
    {
        FunctionModuleDefinition? captured = null;
        var writer = Substitute.For<IAbapRepositoryWriter>();
        writer.PutFunctionModuleAsync(Arg.Do<FunctionModuleDefinition>(definition => captured = definition), Arg.Any<CancellationToken>())
            .Returns(new RepositoryWriteResult("function_module", "Z_DEMO", "created", true, "$TMP", true, "ok"));
        var tools = new SapWriteTools(writer);

        await tools.SapPutFunctionModule(
            "Z_DEMO",
            "ZFOO",
            "Demo",
            "  RETURN.",
            CancellationToken.None,
            remoteEnabled: true,
            importing: [new FunctionParameterInput("IV_X", "CHAR1", DefaultValue: " ", Description: "X")],
            tables: [new FunctionParameterInput("ET_RETURN", "BAPIRET2", Optional: true)],
            exceptions: ["NOT_FOUND"]);

        Assert.NotNull(captured);
        Assert.True(captured.RemoteEnabled);
        var parameter = Assert.Single(captured.Importing);
        Assert.Null(parameter.DefaultValue);
        Assert.Equal("X", parameter.Description);
        Assert.True(Assert.Single(captured.Tables).Optional);
        Assert.Empty(captured.Exporting);
        Assert.Equal(["NOT_FOUND"], captured.Exceptions);
    }

    [Fact]
    public async Task WriterRefusalsBecomeToolErrors()
    {
        var writer = Substitute.For<IAbapRepositoryWriter>();
        writer.DeleteObjectAsync("domain", "ZDOM", Arg.Any<CancellationToken>())
            .Returns<RepositoryWriteResult>(_ => throw new RepositoryWriteException("Domain ZDOM was not found.", isNotFound: true));
        var tools = new SapWriteTools(writer);

        var error = await Assert.ThrowsAsync<McpException>(() => tools.SapDeleteObject("domain", "ZDOM", CancellationToken.None));

        Assert.Contains("ZDOM was not found", error.Message);
        Assert.Contains("sap_list_repository_objects", error.Message);
    }

    private static List<string> RegisteredToolNames(bool allowWrite)
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithSapTools(allowWrite, McpJsonUtilities.DefaultOptions);
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<McpServerTool>().Select(tool => tool.ProtocolTool.Name).ToList();
    }
}
