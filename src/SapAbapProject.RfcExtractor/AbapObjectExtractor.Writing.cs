using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;
using SapAbapProject.RfcExtractor.Writing;

namespace SapAbapProject.RfcExtractor;

/// <summary>
/// Repository writes. Requests are validated locally first; then a retryable
/// RFC_PING replaces a connection that went stale while idle; then the write
/// itself runs once under the connection lock and is never retried.
/// </summary>
public sealed partial class AbapObjectExtractor : IAbapRepositoryWriter
{
    private AbapRepositoryWriter? _writer;

    private AbapRepositoryWriter Writer =>
        _writer ??= new AbapRepositoryWriter(new ExtractorRfcSession(this), Language);

    public async Task<SyntaxCheckResult> CheckSyntaxAsync(SyntaxCheckRequest request, CancellationToken cancellationToken = default)
    {
        var plan = AbapRepositoryWriter.NormalizeSyntaxCheck(request);
        // Read-only: safe to repeat once on a stale connection.
        return await RunAsync(() => Writer.CheckSyntax(plan), cancellationToken);
    }

    public Task<RepositoryWriteResult> CreateProgramAsync(ProgramCreateRequest request, CancellationToken cancellationToken = default)
    {
        var plan = RepositoryWriteRules.NormalizeProgramCreate(request);
        return RunWriteAsync(() => Writer.CreateProgram(plan), cancellationToken);
    }

    public Task<RepositoryWriteResult> UpdateSourceAsync(SourceUpdateRequest request, CancellationToken cancellationToken = default)
    {
        var plan = RepositoryWriteRules.NormalizeSourceUpdate(request);
        return RunWriteAsync(() => Writer.UpdateSource(plan), cancellationToken);
    }

    public Task<RepositoryWriteResult> CreateFunctionGroupAsync(FunctionGroupCreateRequest request, CancellationToken cancellationToken = default)
    {
        var plan = RepositoryWriteRules.NormalizeFunctionGroupCreate(request);
        return RunWriteAsync(() => Writer.CreateFunctionGroup(plan), cancellationToken);
    }

    public Task<RepositoryWriteResult> PutFunctionModuleAsync(FunctionModuleDefinition definition, CancellationToken cancellationToken = default)
    {
        var plan = RepositoryWriteRules.NormalizeFunctionModule(definition);
        return RunWriteAsync(() => Writer.PutFunctionModule(plan), cancellationToken);
    }

    public Task<RepositoryWriteResult> DeleteObjectAsync(string objectType, string name, CancellationToken cancellationToken = default)
    {
        var target = RepositoryWriteRules.NormalizeDelete(objectType, name);
        return RunWriteAsync(() => Writer.Delete(target), cancellationToken);
    }

    public Task<RepositoryWriteResult> PutDomainAsync(DomainDefinition definition, CancellationToken cancellationToken = default) =>
        PutDictionaryObjectAsync("domain", "DOMA", "Z_MCP_DDIC_PUT_DOMAIN", definition.Package,
            RepositoryRfcPayloads.DomainPut(definition, Language), cancellationToken);

    public Task<RepositoryWriteResult> PutDataElementAsync(DataElementDefinition definition, CancellationToken cancellationToken = default) =>
        PutDictionaryObjectAsync("data_element", "DTEL", "Z_MCP_DDIC_PUT_DTEL", definition.Package,
            RepositoryRfcPayloads.DataElementPut(definition, Language), cancellationToken);

    public Task<RepositoryWriteResult> PutStructureAsync(StructureDefinition definition, CancellationToken cancellationToken = default) =>
        PutDictionaryObjectAsync("structure", "TABL", "Z_MCP_DDIC_PUT_TABLE", definition.Package,
            RepositoryRfcPayloads.StructurePut(definition, Language), cancellationToken);

    public Task<RepositoryWriteResult> PutTableAsync(TableDefinition definition, CancellationToken cancellationToken = default)
    {
        var parameters = RepositoryRfcPayloads.TablePut(definition, Language);
        var plan = new DictionaryPutPlan(
            "table",
            (string)parameters["IV_NAME"]!,
            "TABL",
            "Z_MCP_DDIC_PUT_TABLE",
            RepositoryWriteRules.LocalPackage(definition.Package),
            parameters);
        return RunWriteAsync(() => Writer.PutTable(plan), cancellationToken);
    }

    public Task<RepositoryWriteResult> PutTableTypeAsync(TableTypeDefinition definition, CancellationToken cancellationToken = default) =>
        PutDictionaryObjectAsync("table_type", "TTYP", "Z_MCP_DDIC_PUT_TTYP", definition.Package,
            RepositoryRfcPayloads.TableTypePut(definition, Language), cancellationToken);

    private string Language => SapLanguageCode.Resolve(_settings.Language);

    private Task<RepositoryWriteResult> PutDictionaryObjectAsync(
        string kind,
        string tadirObject,
        string helper,
        string? package,
        Dictionary<string, object?> parameters,
        CancellationToken cancellationToken)
    {
        var plan = new DictionaryPutPlan(
            kind,
            (string)parameters["IV_NAME"]!,
            tadirObject,
            helper,
            RepositoryWriteRules.LocalPackage(package),
            parameters);
        return RunWriteAsync(() => Writer.PutDictionaryObject(plan), cancellationToken);
    }

    private async Task<RepositoryWriteResult> RunWriteAsync(Func<RepositoryWriteResult> write, CancellationToken cancellationToken)
    {
        await RunAsync(() =>
        {
            using var ping = EnsureConnection().CreateFunction("RFC_PING");
            ping.Invoke();
            return true;
        }, cancellationToken);

        return await RunAsync(write, cancellationToken, retryOnStaleConnection: false);
    }

    /// <summary>
    /// <see cref="IRfcSession"/> over the extractor's connection. Only used from
    /// work that already holds the connection lock.
    /// </summary>
    private sealed class ExtractorRfcSession : IRfcSession
    {
        private readonly AbapObjectExtractor _owner;

        public ExtractorRfcSession(AbapObjectExtractor owner)
        {
            _owner = owner;
        }

        public IReadOnlyDictionary<string, object?> Call(string functionName, IReadOnlyDictionary<string, object?> parameters)
        {
            using var function = _owner.EnsureConnection().CreateFunction(functionName);
            return RfcRuntimeInvoker.Invoke(function, functionName, parameters, int.MaxValue).Output;
        }

        public IReadOnlyList<IReadOnlyDictionary<string, string>> ReadTable(string table, IReadOnlyList<string> fields, string where, int maxRows) =>
            _owner.Table.ReadTableWithMetadata(table, fields, where, maxRows, 0).Rows;

        public IReadOnlyList<string>? ReadProgramSource(string programName) =>
            _owner.Table.ReadProgramSource(programName);

        public void DropConnection() => _owner.ResetConnection();

        public void ForgetDictionaryObject(string name) => _owner._fieldCatalogs.Remove(name);

        public void ForgetFunction(string functionName) =>
            RfcMetadataCache.RemoveFunction(_owner.EnsureConnection().GetAttributes().SystemId, functionName);
    }
}
