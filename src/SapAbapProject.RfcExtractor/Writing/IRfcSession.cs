namespace SapAbapProject.RfcExtractor.Writing;

/// <summary>
/// The SAP operations the repository writer needs. <see cref="AbapObjectExtractor"/>
/// implements it over its single connection (always inside its connection lock);
/// tests replace it with a fake.
/// </summary>
internal interface IRfcSession
{
    /// <summary>Calls a remote-enabled function module and returns its output parameters.</summary>
    IReadOnlyDictionary<string, object?> Call(string functionName, IReadOnlyDictionary<string, object?> parameters);

    /// <summary>Reads table rows through RFC_READ_TABLE.</summary>
    IReadOnlyList<IReadOnlyDictionary<string, string>> ReadTable(string table, IReadOnlyList<string> fields, string where, int maxRows);

    /// <summary>Reads the stored source of a program or include, or null when it does not exist.</summary>
    IReadOnlyList<string>? ReadProgramSource(string programName);

    /// <summary>
    /// Closes the SAP session so the next call opens a fresh one. Needed after a
    /// function group changed: the old session keeps the stale program load.
    /// </summary>
    void DropConnection();

    /// <summary>
    /// Discards the locally cached interface of a function module. Needed when its
    /// interface changes in SAP: the RFC SDK caches it for the whole process, even
    /// across reconnects. Must be called while the session is still connected.
    /// </summary>
    void ForgetFunction(string functionName);

    /// <summary>
    /// Discards what is cached locally about a Dictionary object (the field catalog
    /// used to validate table reads). Needed when its definition changes in SAP.
    /// </summary>
    void ForgetDictionaryObject(string name);
}
