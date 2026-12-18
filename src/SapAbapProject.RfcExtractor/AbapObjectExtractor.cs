using SapAbapProject.Core.Interfaces;
using SapAbapProject.Core.Models;
using SapAbapProject.RfcExtractor.Extractors;
using SapNwRfc;
using SapNwRfc.Exceptions;

namespace SapAbapProject.RfcExtractor;

public sealed partial class AbapObjectExtractor : IAbapExtractor
{
    private readonly SapConnectionSettings _settings;
    private readonly IReadOnlyList<string> _descriptionLanguages;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly Dictionary<string, IReadOnlyList<DdicField>> _fieldCatalogs = new(StringComparer.OrdinalIgnoreCase);
    private SapConnection? _connection;

    private FunctionModuleExtractor? _fmExtractor;
    private DataElementExtractor? _dtelExtractor;
    private DomainExtractor? _domaExtractor;
    private TableDefinitionExtractor? _tableExtractor;
    private TableDefinitionExtractor? _structureExtractor;
    private TableTypeExtractor? _ttypExtractor;

    public AbapObjectExtractor(SapConnectionSettings settings)
    {
        _settings = settings;
        _descriptionLanguages = settings.DescriptionLanguages is { Count: > 0 }
            ? settings.DescriptionLanguages.Select(SapLanguageCode.Resolve).Distinct().ToList()
            : SapLanguageCode.DefaultCascade(settings.Language);
    }

    private SapConnection EnsureConnection()
    {
        if (_connection is not null)
        {
            if (_connection.IsValid)
                return _connection;

            ResetConnection();
        }

        if (!SapRfcSdkManager.IsLoaded)
        {
            if (!SapRfcSdkManager.EnsureSdkLoaded())
                throw new InvalidOperationException(
                    "SAP NetWeaver RFC SDK is not configured. Please configure the SDK path in the extension settings.");
        }

        var connParams = new SapConnectionParameters
        {
            Client = _settings.Client,
            User = _settings.User,
            Password = _settings.Password,
            Language = _settings.Language,
        };

        if (!string.IsNullOrEmpty(_settings.MessageServerHost) && !string.IsNullOrEmpty(_settings.Group))
        {
            connParams.MessageServerHost = _settings.MessageServerHost;
            connParams.LogonGroup = _settings.Group;
            if (!string.IsNullOrEmpty(_settings.SystemId))
                connParams.SystemId = _settings.SystemId;
        }
        else
        {
            connParams.AppServerHost = _settings.AppServerHost;
            connParams.SystemNumber = _settings.SystemNumber;
        }

        if (_settings.UseSncConnection && !string.IsNullOrEmpty(_settings.SncPartnerName))
        {
            connParams.SncMode = "1";
            connParams.SncPartnerName = _settings.SncPartnerName;
            if (!string.IsNullOrEmpty(_settings.SncLibraryPath))
                connParams.SncLibraryPath = _settings.SncLibraryPath;
            if (!string.IsNullOrEmpty(_settings.SncQop))
                connParams.SncQop = _settings.SncQop;
        }

        if (!string.IsNullOrEmpty(_settings.SapRouter))
            connParams.SapRouter = _settings.SapRouter;

        // Only cache the connection once Connect() succeeded; otherwise a failed
        // logon would leave a dead handle behind for every later call.
        var connection = new SapConnection(connParams);
        try
        {
            SapConnectionOpener.Connect(connection, SapConnectionOpener.DefaultExtraParameters);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        _connection = connection;
        return _connection;
    }

    /// <summary>
    /// Drops the current connection and every extractor bound to it, so the
    /// next call reconnects. Called after communication failures and short
    /// dumps, both of which leave the SAP session closed.
    /// </summary>
    private void ResetConnection()
    {
        var connection = _connection;
        _connection = null;
        _fmExtractor = null;
        _dtelExtractor = null;
        _domaExtractor = null;
        _tableExtractor = null;
        _structureExtractor = null;
        _ttypExtractor = null;

        try { connection?.Dispose(); }
        catch (SapException) { /* The handle is already gone. */ }
    }

    /// <summary>
    /// Runs <paramref name="work"/> under the connection lock. When the call
    /// fails because the connection was lost, the connection is reset; calls
    /// that are safe to repeat are retried once if the connection merely went
    /// stale while idle.
    /// </summary>
    private async Task<T> RunAsync<T>(
        Func<Task<T>> work,
        CancellationToken cancellationToken,
        bool retryOnStaleConnection = true)
    {
        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            try
            {
                return await work();
            }
            catch (SapException ex) when (SapErrorClassifier.IsConnectionLost(ex))
            {
                ResetConnection();
                if (!retryOnStaleConnection || !SapErrorClassifier.IsStaleConnection(ex))
                    throw;
            }

            return await work();
        }
        finally { _connectionLock.Release(); }
    }

    private Task<T> RunAsync<T>(
        Func<T> work,
        CancellationToken cancellationToken,
        bool retryOnStaleConnection = true) =>
        RunAsync(() => Task.Run(work, cancellationToken), cancellationToken, retryOnStaleConnection);

    private FunctionModuleExtractor FunctionModule => _fmExtractor ??= new FunctionModuleExtractor(EnsureConnection(), _descriptionLanguages);
    private DataElementExtractor DataElement => _dtelExtractor ??= new DataElementExtractor(EnsureConnection(), _descriptionLanguages);
    private DomainExtractor Domain => _domaExtractor ??= new DomainExtractor(EnsureConnection(), _descriptionLanguages);
    private TableDefinitionExtractor Table => _tableExtractor ??= TableDefinitionExtractor.ForTables(EnsureConnection(), _descriptionLanguages);
    private TableDefinitionExtractor Structure => _structureExtractor ??= TableDefinitionExtractor.ForStructures(EnsureConnection(), _descriptionLanguages);
    private TableTypeExtractor TableType => _ttypExtractor ??= new TableTypeExtractor(EnsureConnection(), _descriptionLanguages);

    public Task TestConnectionAsync(CancellationToken cancellationToken = default) =>
        RunAsync(() =>
        {
            var conn = EnsureConnection();
            using var func = conn.CreateFunction("RFC_PING");
            func.Invoke();
            return true;
        }, cancellationToken);

    public Task<IReadOnlyList<string>> GetPackagesAsync(
        string searchPattern = "*",
        CancellationToken cancellationToken = default) =>
        RunAsync(() =>
        {
            var conn = EnsureConnection();
            using var func = conn.CreateFunction("RFC_READ_TABLE");
            var where = $"DEVCLASS LIKE '{SapRfcQuery.LikePattern(searchPattern)}'";
            var output = func.Invoke<RfcReadTableOutput>(new RfcReadTableInput
            {
                QueryTable = "TDEVC",
                Delimiter = "|",
                RowCount = 500,
                Fields = [new RfcTableField { FieldName = "DEVCLASS" }],
                Options = [new RfcReadTableOption { Text = where }],
            });

            var data = output.Data ?? [];
            return (IReadOnlyList<string>)data
                .Select(r => r.Wa.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .OrderBy(s => s)
                .ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<string>> GetFunctionGroupsAsync(
        string? packageFilter = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(() =>
        {
            var conn = EnsureConnection();
            using var func = conn.CreateFunction("RFC_READ_TABLE");

            var where = string.IsNullOrEmpty(packageFilter)
                ? "PGMID = 'R3TR' AND OBJECT = 'FUGR'"
                : $"PGMID = 'R3TR' AND OBJECT = 'FUGR' AND DEVCLASS = '{SapRfcQuery.Literal(packageFilter!)}'";

            var output = func.Invoke<RfcReadTableOutput>(new RfcReadTableInput
            {
                QueryTable = "TADIR",
                Delimiter = "|",
                RowCount = 1000,
                Fields = [new RfcTableField { FieldName = "OBJ_NAME" }],
                Options = [new RfcReadTableOption { Text = where }],
            });

            var data = output.Data ?? [];
            return (IReadOnlyList<string>)data
                .Select(r => r.Wa.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .OrderBy(s => s)
                .ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<AbapObjectSummary>> ListFunctionModulesAsync(
        string? namePattern = null,
        string? packageFilter = null,
        string? functionGroupFilter = null,
        int maxRows = 1000,
        bool remoteOnly = false,
        CancellationToken cancellationToken = default) =>
        RunAsync(() => FunctionModule.ListAsync(
            namePattern,
            packageFilter,
            functionGroupFilter,
            NormalizeMaxRows(maxRows, 1000),
            remoteOnly,
            cancellationToken), cancellationToken);

    public Task<IReadOnlyList<AbapObjectSummary>> ListTablesAsync(
        string? namePattern = null,
        string? packageFilter = null,
        bool includeStructures = false,
        int maxRows = 1000,
        CancellationToken cancellationToken = default) =>
        RunAsync(async () =>
        {
            var normalizedMaxRows = NormalizeMaxRows(maxRows, 1000);
            var tables = await Table.ListAsync(namePattern, packageFilter, normalizedMaxRows, cancellationToken);
            if (!includeStructures) return tables;

            var structures = await Structure.ListAsync(namePattern, packageFilter, normalizedMaxRows, cancellationToken);
            return (IReadOnlyList<AbapObjectSummary>)tables.Concat(structures).ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<RepositoryObjectSummary>> ListRepositoryObjectsAsync(
        string? objectType = null,
        string? namePattern = null,
        string? packageFilter = null,
        int maxRows = 1000,
        CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<RepositoryObjectSummary>>(() =>
        {
            var conditions = new List<string> { "PGMID = 'R3TR'" };
            if (!string.IsNullOrWhiteSpace(objectType))
                conditions.Add($"OBJECT = '{SapRfcQuery.Literal(objectType!.Trim().ToUpperInvariant())}'");
            if (!string.IsNullOrWhiteSpace(namePattern))
                conditions.Add($"OBJ_NAME LIKE '{SapRfcQuery.LikePattern(namePattern!.Trim().ToUpperInvariant())}'");
            if (!string.IsNullOrWhiteSpace(packageFilter))
                conditions.Add($"DEVCLASS = '{SapRfcQuery.Literal(packageFilter!.Trim().ToUpperInvariant())}'");

            var result = Table.ReadTableWithMetadata(
                "TADIR",
                ["PGMID", "OBJECT", "OBJ_NAME", "DEVCLASS"],
                string.Join(" AND ", conditions),
                NormalizeMaxRows(maxRows, 1000),
                0);

            return result.Rows
                .Select(row => new RepositoryObjectSummary(
                    ProgramId: GetValue(row, "PGMID").Trim(),
                    ObjectType: GetValue(row, "OBJECT").Trim(),
                    Name: GetValue(row, "OBJ_NAME").Trim(),
                    PackageName: NullIfBlank(GetValue(row, "DEVCLASS").Trim())))
                .Where(item => item.Name.Length > 0)
                .ToList();
        }, cancellationToken);

    public Task<AbapObject?> GetFunctionModuleAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(name, nameof(name));
        return RunAsync(() => FunctionModule.ExtractByNameAsync(normalizedName, cancellationToken), cancellationToken);
    }

    public Task<AbapObject?> GetTableAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(name, nameof(name));
        return RunAsync(() => Table.ExtractByNameAsync(normalizedName, cancellationToken), cancellationToken);
    }

    public Task<AbapObject?> GetStructureAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(name, nameof(name));
        return RunAsync(() => Structure.ExtractByNameAsync(normalizedName, cancellationToken), cancellationToken);
    }

    public Task<AbapObject?> GetDataElementAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(name, nameof(name));
        return RunAsync(() => DataElement.ExtractByNameAsync(normalizedName, cancellationToken), cancellationToken);
    }

    public Task<AbapObject?> GetDomainAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(name, nameof(name));
        return RunAsync(() => Domain.ExtractByNameAsync(normalizedName, cancellationToken), cancellationToken);
    }

    public Task<AbapObject?> GetTableTypeAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(name, nameof(name));
        return RunAsync(() => TableType.ExtractByNameAsync(normalizedName, cancellationToken), cancellationToken);
    }

    public async Task<AbapSourceResult?> GetAbapSourceAsync(
        string name,
        string sourceKind,
        CancellationToken cancellationToken = default)
    {
        var normalizedKind = sourceKind.Trim().ToLowerInvariant();
        if (normalizedKind == "function_module")
        {
            var functionModule = await GetFunctionModuleAsync(name.Trim().ToUpperInvariant(), cancellationToken);
            return functionModule is null
                ? null
                : new AbapSourceResult(
                    functionModule.Name,
                    normalizedKind,
                    functionModule.PackageName,
                    functionModule.SourceCode);
        }

        var objectName = SapRfcQuery.Identifier(name, nameof(name));
        string reportName;
        string tadirType;
        string tadirName;

        switch (normalizedKind)
        {
            case "program":
            case "include":
                reportName = objectName;
                tadirType = "PROG";
                tadirName = objectName;
                break;
            case "function_group":
                reportName = objectName.StartsWith("SAPL", StringComparison.Ordinal)
                    ? objectName
                    : $"SAPL{objectName}";
                tadirType = "FUGR";
                tadirName = objectName.StartsWith("SAPL", StringComparison.Ordinal)
                    ? objectName.Substring(4)
                    : objectName;
                break;
            default:
                throw new ArgumentException(
                    "sourceKind must be function_module, program, include, or function_group.",
                    nameof(sourceKind));
        }

        return await RunAsync(() =>
        {
            var lines = Table.ReadProgramSource(reportName);
            if (lines is null || lines.Count == 0)
                return null;

            var packageRows = Table.ReadTableWithMetadata(
                "TADIR",
                ["DEVCLASS"],
                $"PGMID = 'R3TR' AND OBJECT = '{tadirType}' AND OBJ_NAME = '{SapRfcQuery.Literal(tadirName)}'",
                1,
                0);
            var package = packageRows.Rows.Count == 0
                ? null
                : NullIfBlank(GetValue(packageRows.Rows[0], "DEVCLASS").Trim());

            return new AbapSourceResult(
                objectName,
                normalizedKind,
                package,
                string.Join(Environment.NewLine, lines));
        }, cancellationToken);
    }

    public Task<RfcFunctionDefinition> GetRfcFunctionDefinitionAsync(
        string functionName,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(functionName, nameof(functionName));
        return RunAsync(() =>
        {
            EnsureRemoteEnabled(normalizedName, nameof(functionName));
            return RfcRuntimeInvoker.GetDefinition(EnsureConnection().GetFunctionMetadata(normalizedName));
        }, cancellationToken);
    }

    public async Task<RfcExecutionResult> ExecuteRfcAsync(
        string functionName,
        IReadOnlyDictionary<string, object?> parameters,
        int maxTableRows = 500,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = SapRfcQuery.Identifier(functionName, nameof(functionName));

        // The pre-check is a read, so it may reconnect and retry; this also
        // replaces a connection that went stale while idle before the real call.
        await RunAsync(() =>
        {
            EnsureRemoteEnabled(normalizedName, nameof(functionName));
            return true;
        }, cancellationToken);

        // The call itself may change SAP data, so it is never repeated.
        return await RunAsync(() =>
        {
            using var function = EnsureConnection().CreateFunction(normalizedName);
            return RfcRuntimeInvoker.Invoke(
                function,
                normalizedName,
                parameters,
                Math.Min(Math.Max(maxTableRows, 1), 5000));
        }, cancellationToken, retryOnStaleConnection: false);
    }

    public Task<TableReadResult> ReadTableAsync(
        string tableName,
        IReadOnlyList<string> fields,
        string? whereClause = null,
        int maxRows = 100,
        int rowSkip = 0,
        CancellationToken cancellationToken = default)
    {
        var normalizedTable = SapRfcQuery.Identifier(tableName, nameof(tableName));
        var normalizedFields = fields.Select(field => SapRfcQuery.Identifier(field, nameof(fields))).ToList();

        return RunAsync(() =>
        {
            var catalog = GetFieldCatalog(normalizedTable)
                ?? throw new ArgumentException(
                    $"Table or view '{normalizedTable}' does not exist or is not active in the ABAP Dictionary. " +
                    "Use sap_list_tables or sap_list_repository_objects to find the right name.",
                    nameof(tableName));
            RfcReadTableGuard.Validate(normalizedTable, catalog, normalizedFields, whereClause);

            return Table.ReadTableWithMetadata(
                normalizedTable,
                normalizedFields,
                whereClause,
                Math.Min(Math.Max(maxRows, 1), 10000),
                Math.Max(rowSkip, 0));
        }, cancellationToken);
    }

    public Task<IReadOnlyList<AbapObject>> ExtractObjectsAsync(
        ImportOptions options,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<AbapObject>>(async () =>
        {
            var conn = EnsureConnection();

            var extractors = new List<IObjectExtractor>();
            foreach (var objectType in options.ObjectTypes)
            {
                var extractor = CreateExtractor(objectType, conn);
                if (extractor is not null)
                    extractors.Add(extractor);
            }

            var allObjects = new List<AbapObject>();
            int totalTypes = extractors.Count;
            int processed = 0;

            foreach (var extractor in extractors)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new ImportProgress
                {
                    CurrentObject = $"Extracting {extractor.ObjectType}...",
                    ObjectType = extractor.ObjectType,
                    ProcessedCount = processed,
                    TotalCount = totalTypes,
                });

                try
                {
                    var objects = await extractor.ExtractAsync(options, cancellationToken);
                    allObjects.AddRange(objects);

                    progress?.Report(new ImportProgress
                    {
                        CurrentObject = $"Extracted {objects.Count} {extractor.ObjectType} objects",
                        ObjectType = extractor.ObjectType,
                        ProcessedCount = ++processed,
                        TotalCount = totalTypes,
                    });
                }
                catch (Exception ex) when (ex is not SapException sapException || !SapErrorClassifier.IsConnectionLost(sapException))
                {
                    progress?.Report(new ImportProgress
                    {
                        CurrentObject = $"Error extracting {extractor.ObjectType}: {ex.Message}",
                        ObjectType = extractor.ObjectType,
                        ProcessedCount = ++processed,
                        TotalCount = totalTypes,
                        IsError = true,
                        ErrorMessage = ex.Message,
                    });
                }
            }

            return allObjects;
        }, cancellationToken, retryOnStaleConnection: false);

    /// <summary>
    /// Returns the cached DDIC field list of a table or view, or null when it
    /// does not exist. When DDIF_FIELDINFO_GET itself is unavailable (not
    /// remote-enabled, not authorized) an empty list is returned, which
    /// disables local validation and leaves the decision to RFC_READ_TABLE.
    /// </summary>
    private IReadOnlyList<DdicField>? GetFieldCatalog(string tableName)
    {
        if (_fieldCatalogs.TryGetValue(tableName, out var cached))
            return cached;

        IReadOnlyList<DdicField>? catalog;
        try
        {
            catalog = Table.ReadFieldCatalog(tableName);
        }
        catch (SapException ex) when (!SapErrorClassifier.IsConnectionLost(ex))
        {
            catalog = [];
        }

        if (catalog is not null)
            _fieldCatalogs[tableName] = catalog;
        return catalog;
    }

    /// <summary>
    /// Calling a function module that is not remote-enabled short-dumps with
    /// CALL_FUNCTION_NOT_REMOTE and closes the RFC session, so check TFDIR first.
    /// When TFDIR cannot be read (missing authorization) the check is skipped.
    /// </summary>
    private void EnsureRemoteEnabled(string functionName, string parameterName)
    {
        string? mode;
        try
        {
            mode = Table.ReadFunctionMode(functionName);
        }
        catch (SapException ex) when (!SapErrorClassifier.IsConnectionLost(ex))
        {
            return;
        }

        if (mode is null)
        {
            throw new ArgumentException(
                $"Function module '{functionName}' does not exist. Use sap_list_rfcs to search remote-enabled function modules.",
                parameterName);
        }

        if (mode != "R")
        {
            throw new ArgumentException(
                $"Function module '{functionName}' is not remote-enabled (TFDIR-FMODE = '{mode}'), so it cannot be called over RFC " +
                "(SAP would short-dump with CALL_FUNCTION_NOT_REMOTE). Use sap_list_rfcs to find a remote-enabled alternative, " +
                "or sap_get_function_module to read its source and signature.",
                parameterName);
        }
    }

    private IObjectExtractor? CreateExtractor(AbapObjectType type, SapConnection conn) => type switch
    {
        AbapObjectType.FunctionModule => FunctionModule,
        AbapObjectType.DataElement => DataElement,
        AbapObjectType.Domain => Domain,
        AbapObjectType.TransparentTable => Table,
        AbapObjectType.Structure => Structure,
        AbapObjectType.TableType => TableType,
        _ => null,
    };

    private static int NormalizeMaxRows(int maxRows, int defaultValue) =>
        Math.Min(maxRows > 0 ? maxRows : defaultValue, 10000);

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string GetValue(IReadOnlyDictionary<string, string> row, string key) =>
        row.TryGetValue(key, out var value) ? value : string.Empty;

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
        _connectionLock.Dispose();
    }
}
