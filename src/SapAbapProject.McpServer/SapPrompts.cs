using System.ComponentModel;
using ModelContextProtocol.Server;

namespace SapAbapProject.McpServer;

/// <summary>
/// Reusable prompts that walk an agent through common SAP investigation
/// workflows using this server's tools.
/// </summary>
[McpServerPromptType]
public sealed class SapPrompts
{
    [McpServerPrompt(Name = "sap_explore_table", Title = "Explore an SAP table")]
    [Description("Inspect a table's structure and sample data to answer a question about it.")]
    public static string ExploreTable(
        [Description("Table or view name, e.g. EKKO.")] string table,
        [Description("Optional question to answer with the table's data.")] string? question = null) =>
        $"""
        Explore the SAP table {table.Trim().ToUpperInvariant()}{(string.IsNullOrWhiteSpace(question) ? "." : $" to answer: {question}")}

        1. Call sap_get_table (or sap_get_structure if it is a structure) to learn the key fields, field names, and lengths.
        2. Pick only the fields you need. Their lengths plus one separator each must stay within 512 characters.
        3. Call sap_read_table with those fields, a selective ABAP SQL `where` (single-quoted literals in internal format), and maxRows of 20 or less to sample the data.
        4. For coded fields, resolve meanings with sap_get_data_element / sap_get_domain or the related text table instead of guessing.
        5. Summarize what the table holds and answer the question, citing the fields you used.

        {SapUsageGuide.Markdown}
        """;

    [McpServerPrompt(Name = "sap_explain_function_module", Title = "Explain a function module")]
    [Description("Read a function module's source and signature and explain what it does.")]
    public static string ExplainFunctionModule(
        [Description("Function module name, e.g. BAPI_PO_GETDETAIL1.")] string name) =>
        $"""
        Explain the SAP function module {name.Trim().ToUpperInvariant()}.

        1. Call sap_get_function_module to read its source and signature.
        2. Describe its purpose, each parameter (direction, type, optional or required), and the exceptions it raises.
        3. Identify the tables it reads or writes and any function modules or classes it calls. Read those with sap_get_function_module or sap_get_abap_source only when needed to explain the behavior.
        4. State whether it is remote-enabled (sap_get_rfc_definition succeeds only for RFCs) and whether calling it changes data.

        {SapUsageGuide.Markdown}
        """;

    [McpServerPrompt(Name = "sap_call_rfc_safely", Title = "Call an RFC safely")]
    [Description("Plan and run an RFC/BAPI call with parameter checks and explicit confirmation for data-changing calls.")]
    public static string CallRfcSafely(
        [Description("Remote-enabled function module name.")] string functionName,
        [Description("What the call should achieve.")] string goal) =>
        $"""
        Goal: {goal}
        Function: {functionName.Trim().ToUpperInvariant()}

        1. Call sap_get_rfc_definition and list the parameters you will pass, using SAP internal formats.
        2. Decide whether the call changes data (create, change, release, post, delete, save, or commit). If it does, show the user the exact parameters and wait for explicit confirmation before calling sap_execute_rfc. Do not call BAPI_TRANSACTION_COMMIT unless the user asked for it.
        3. Call sap_execute_rfc with a small maxTableRows.
        4. Check the RETURN / ET_RETURN table: any message of type E or A means the call failed even though the tool succeeded.
        5. Report the outcome and the relevant output fields.

        {SapUsageGuide.Markdown}
        """;

    [McpServerPrompt(Name = "sap_find_business_data", Title = "Find where SAP stores something")]
    [Description("Locate the tables, function modules, and programs behind a business topic.")]
    public static string FindBusinessData(
        [Description("Business topic, e.g. 'purchase order release strategy' or 'customer open items'.")] string topic) =>
        $"""
        Find where SAP stores and processes: {topic}

        1. Start from the standard tables and BAPIs you know for this topic, then confirm each one exists with sap_get_table or sap_list_rfcs (narrow name patterns).
        2. Look for customer objects with sap_list_repository_objects (namePattern 'Z*' or 'Y*', objectType TABL, FUGR, or PROG) and their packages.
        3. Read small samples with sap_read_table (selected fields, selective where, maxRows of 20 or less) to confirm the data matches the topic.
        4. Return a short map: tables and key fields, relevant RFCs/BAPIs (state which change data), and custom objects, with how they relate.

        {SapUsageGuide.Markdown}
        """;
}
