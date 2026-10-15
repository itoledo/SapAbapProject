namespace SapAbapProject.McpServer;

/// <summary>
/// Usage guide served as the <c>sap://guide</c> resource and embedded in the
/// prompts. It captures the mistakes agents made most often in production logs.
/// </summary>
internal static class SapUsageGuide
{
    public const string Markdown = """
        # Using the SAP MCP server

        ## Pick the right tool
        - Field lists of tables/structures: `sap_get_table` / `sap_get_structure`, not `sap_read_table` on DD03L.
        - Fixed values of a domain: `sap_get_domain`, not DD07L/DD07T.
        - Function module source and signature: `sap_get_function_module` (works for non-RFC modules too).
        - Program or include source: `sap_get_abap_source` with `sourceKind` = `program` or `include`.
        - Callable functions: `sap_list_rfcs` lists only remote-enabled modules. Only those can be used with `sap_get_rfc_definition` and `sap_execute_rfc`.
        - TADIR listings (`sap_list_repository_objects`) also contain inactive or deleted objects; a listed name may not be readable.

        ## sap_read_table (RFC_READ_TABLE)
        - A returned row holds at most 512 characters: the sum of the selected field lengths plus one separator per field. Select only the fields you need.
        - STRING/RAWSTRING fields cannot be read, and the raw content fields of long texts (STXL) and SAPoffice documents (SOFFCONT1) are too wide or compressed to be useful this way.
        - `where` is native ABAP SQL without the WHERE keyword: single-quoted literals, `=`/`<>`/`>=`/`LIKE`/`IN (...)`, `AND`/`OR`.
        - Use SAP internal formats: dates `'20240131'`, document numbers with leading zeros (`EBELN = '4500000012'`), material numbers as stored.
        - Page large results with `maxRows` and `rowSkip`.
        - Requests are validated against the dictionary first; the error message names the wrong field or clause.

        ## sap_execute_rfc
        - Call `sap_get_rfc_definition` first and pass parameters with exactly those names.
        - BAPIs normally report problems in a `RETURN` / `ET_RETURN` table (type E/A = error) instead of failing. Always check it.
        - Data-changing calls (`*_CREATE*`, `*_CHANGE`, `*_RELEASE`, `*_POST*`, `*_DELETE`, `*_SAVE*`, `BAPI_TRANSACTION_COMMIT`) need the user's explicit confirmation of that exact call. Prefer a QA system.
        - Keep `maxTableRows` small; very large outputs can overflow the client's context.

        ## Errors
        - Tool errors include the RFC result code, the ABAP exception key (for example `FIELD_NOT_VALID`, `DATA_BUFFER_EXCEEDED`), and a hint. Fix the request instead of retrying it unchanged.
        - "Connection lost" or "short dump" errors close the SAP session; the server reconnects on the next call. They say nothing about the business logic of the request, so do not draw conclusions about data or rules from them.
        - Logon failures: stop and tell the user. Repeated attempts can lock the SAP user.

        ## Performance
        - The server uses a single SAP connection, so parallel calls run one after another. Avoid fanning out many slow calls (broad `sap_list_rfcs` patterns are slow).
        """;
}
