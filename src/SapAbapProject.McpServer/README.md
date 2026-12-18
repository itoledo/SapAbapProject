# SAP ABAP MCP Server

A [Model Context Protocol](https://modelcontextprotocol.io/) 2.1 server that exposes
a live SAP system through the SAP NetWeaver RFC SDK. It lets an LLM agent discover
repository and Dictionary objects, inspect RFC signatures, read ABAP source and
tables, and execute remote-enabled function modules with structured JSON input and
output.

This is a thin wrapper over the same `SapAbapProject.RfcExtractor` core that powers
the Visual Studio extension, so anything you can extract into an `.abap` file you
can also fetch via these tools.

> **Intended for development environments.** `sap_read_table` can read any table
> visible to the SAP user. `sap_execute_rfc` can invoke any RFC authorized for that
> user, including functions that modify business data or commit transactions. Use a
> dedicated least-privilege SAP account and do not point this server at production.

## Tools exposed

| Tool | Purpose |
|------|---------|
| `sap_test_connection` | RFC_PING — verify connectivity. |
| `sap_list_packages` | List `DEVCLASS` matching a wildcard pattern. |
| `sap_list_function_groups` | List FUGRs, optionally per package. |
| `sap_list_rfcs` | List remote-enabled function modules. |
| `sap_list_function_modules` | Search all FMs, optionally restricted to RFC-enabled modules. |
| `sap_get_rfc_definition` | Read live RFC parameter, structure, table, and exception metadata. |
| `sap_execute_rfc` | Execute an RFC from arbitrary structured JSON parameters. |
| `sap_list_repository_objects` | Query any TADIR object type such as PROG, CLAS, INTF, FUGR, TABL, or DDLS. |
| `sap_list_dictionary_object_types` | List supported DDIC categories and TADIR codes. |
| `sap_list_dictionary_objects` | List tables, structures, views, data elements, domains, table types, search helps, lock objects, type groups, and CDS DDL sources. |
| `sap_list_tables` | Search transparent tables (and optionally INTTAB structures). |
| `sap_get_function_module` | Source + structured signature for one FM. |
| `sap_get_table` | DDL + field metadata for a transparent table. |
| `sap_get_structure` | DDL + fields for an INTTAB structure. |
| `sap_get_data_element` | Definition + domain reference + labels. |
| `sap_get_domain` | Definition + fixed values. |
| `sap_get_table_type` | Row type + access mode + key fields. |
| `sap_get_abap_source` | Source for a function module, program, include, or function-group main program. |
| `sap_read_table` | Paginated `RFC_READ_TABLE` access for ad-hoc reads. |
| `sap_check_syntax` | ABAP syntax check of a stored program, include, function module, or function group, or of candidate source before saving. Read-only. |

### Repository write tools (only with `SAP_ALLOW_WRITE=1`)

These tools are registered only when the server starts with `SAP_ALLOW_WRITE=1`
(or `true`); otherwise they do not appear in `tools/list` at all. They only accept
customer objects (`Z*`/`Y*`) in local packages (`$*`, default `$TMP`) — there is no
transport support — and every call is logged at Warning level.

| Tool | Purpose |
|------|---------|
| `sap_create_program` | Create a report or include (`RPY_PROGRAM_INSERT`), saved active; reports are syntax-checked afterwards. |
| `sap_update_source` | Replace the source of a report, include, or function module body (`RPY_INCLUDE_UPDATE`). Syntax-checks first and refuses to save on errors unless `force=true`. |
| `sap_create_function_group` | Create a function group (`RS_FUNCTION_POOL_INSERT`). |
| `sap_put_function_module` | Create a function module, or replace it including its interface (delete + insert; the previous version is re-inserted if the insert fails). |
| `sap_delete_object` | Delete a program, include, function module, function group, domain, data element, table, structure, or table type. |
| `sap_put_domain` | Create or change and activate a domain, with fixed values. |
| `sap_put_data_element` | Create or change and activate a domain-based data element. |
| `sap_put_structure` | Create or change and activate a Dictionary structure. |
| `sap_put_table` | Create and activate a transparent table, or append non-key fields to an existing one (no other changes; tables with data cannot be deleted). |
| `sap_put_table_type` | Create or change and activate a standard table type over a structure. |

Deleting and all Dictionary writes go through the remote-enabled helper function
group `ZMCP_HELPERS`, which must exist in the target system (it is a local object;
see `abap/ZMCP_HELPERS/README.md`). Without it those tools fail with a message that
points there; creating programs, function groups, and function modules and updating
source work without it. The rules these tools enforce come from short dumps seen on
real systems: every changed object must already have a TADIR entry in a local
package (otherwise SAP opens a package dialog, which short-dumps over RFC), function
module bodies and syntax-checked source are limited to 72 characters per line, and
after a function group changes the SAP session is reopened so new function modules
can be called immediately.

Object-detail tools return both the rendered ABAP source (`source` field) and a
structured `metadata` object — pick whichever the agent finds easier to reason about.
When the object does not exist they return an error result naming the search tool
to use instead of `null`.

## Resources and prompts

Clients that browse resources and prompts (for example Eclipse Copilot) get:

| Resource | Content |
|----------|---------|
| `sap://guide` | Usage guide for agents: tool selection, `RFC_READ_TABLE` limits, WHERE syntax, rules for data-changing BAPIs. |
| `sap://system` | Connected system, client, user, and languages (never credentials). |
| `sap://table/{name}`, `sap://structure/{name}` | Rendered Dictionary definition. |
| `sap://data-element/{name}`, `sap://domain/{name}` | Rendered Dictionary definition. |
| `sap://function/{name}`, `sap://program/{name}` | ABAP source. |
| `sap://rfc/{name}` | Live RFC interface as JSON. |

| Prompt | Purpose |
|--------|---------|
| `sap_explore_table` | Inspect a table's fields and sample data to answer a question. |
| `sap_explain_function_module` | Explain a function module's purpose, signature, and side effects. |
| `sap_call_rfc_safely` | Plan an RFC/BAPI call, confirm data-changing calls, check `RETURN`. |
| `sap_find_business_data` | Map the tables, RFCs, and custom objects behind a business topic. |

## Errors, validation, and reconnection

- **Actionable errors.** A request filter turns every failure into an `isError`
  result whose text contains the RFC result code, the ABAP exception key (for
  example `FIELD_NOT_VALID` or `DATA_BUFFER_EXCEEDED`, which `RFC_READ_TABLE`
  raises without a message), the T100 message, and a hint about what to fix.
- **`sap_read_table` pre-validation.** Fields and WHERE are checked against
  `DDIF_FIELDINFO_GET` before calling SAP: unknown fields (with suggestions),
  rows wider than 512 characters, STRING fields, and malformed WHERE clauses are
  rejected locally, because on some releases a bad WHERE short-dumps and closes
  the RFC session.
- **Remote-enabled check.** `sap_get_rfc_definition` and `sap_execute_rfc`
  check `TFDIR-FMODE` first; calling a non-RFC function would short-dump with
  `CALL_FUNCTION_NOT_REMOTE`.
- **Fewer round trips.** Connections are opened with the RFC SDK logon parameter
  `USE_REPOSITORY_ROUNDTRIP_OPTIMIZATION=1`, so function and type metadata load in a
  single round trip (a large BAPI interface went from ~18 s to ~3 s on first use).
  List tools read packages and descriptions with batched `IN (...)` queries instead
  of one query per row (65 function modules: ~56 s → ~2 s).
- **Reconnection.** After a communication failure or short dump the connection
  is discarded and re-created on the next call. Read-only calls that hit a
  connection that went stale while idle are retried once; `sap_execute_rfc` is
  never retried.

## Executing an RFC

First call `sap_get_rfc_definition` so the agent knows the exact parameter names,
directions, RFC scalar types, structure fields, and table row fields. Then call
`sap_execute_rfc` with an object such as:

```json
{
  "functionName": "BAPI_USER_GET_DETAIL",
  "parameters": {
    "USERNAME": "DEVELOPER"
  },
  "maxTableRows": 500
}
```

Structures are JSON objects and RFC table parameters are arrays of objects. Tables
with an elementary line type (a single unnamed field, such as the source-code
tables of `SIW_RFC_*`) are arrays of plain values, e.g. `["line 1", "line 2"]`. Dates
accept `yyyyMMdd` or `yyyy-MM-dd`, times accept `HH:mm:ss`, booleans sent to
character fields become `X`/blank, and binary values are base64. Output table
parameters are bounded by `maxTableRows`; truncated parameter names are returned in
`truncatedTableParameters`.

The generic repository catalog intentionally accepts any TADIR object code, while
the dedicated Dictionary catalog provides friendly names for the most common DDIC
types. Detailed rendered definitions are currently provided for tables, structures,
data elements, domains, and table types; other definitions can be queried through
their standard SAP RFCs using `sap_get_rfc_definition` and `sap_execute_rfc`.

## Prerequisites

1. **.NET 10 SDK** on the machine that runs the MCP server.
2. **SAP NetWeaver RFC SDK** installed locally (binary download from SAP — not
   redistributable). Required DLLs: `sapnwrfc.dll`, `icudt50.dll`, `icuin50.dll`,
   `icuuc50.dll`, `libsapucum.dll`.

## Configuration (environment variables)

The server reads everything from environment variables — credentials never come
from the agent.

| Variable | Required | Default | Purpose |
|----------|----------|---------|---------|
| `SAP_RFC_SDK_PATH` | yes | — | Directory containing `sapnwrfc.dll` and ICU DLLs. |
| `SAP_HOST` | conditional | — | Application server hostname for direct logon. |
| `SAP_USER` | yes | — | SAP user. |
| `SAP_PASSWORD` | yes | — | SAP password. |
| `SAP_SYSNR` | no | `00` | System number. |
| `SAP_CLIENT` | no | `100` | Client (mandant). |
| `SAP_LANGUAGE` | no | `EN` | Logon language (ISO 2-char or SAP 1-char). |
| `SAP_DESCRIPTION_LANGUAGES` | no | derived from `SAP_LANGUAGE` + `E` fallback | Comma-separated cascade for object descriptions, e.g. `ES,EN`. The first language with a non-empty description wins. ISO 2-char codes are mapped to SAP single-char codes (`ES`→`S`, `EN`→`E`, `DE`→`D`, ...). |
| `SAP_ROUTER` | no | — | SAProuter string, if needed. |
| `SAP_MSHOST` | conditional | — | Message server host; requires `SAP_GROUP` and `SAP_SYSID`. |
| `SAP_GROUP` | conditional | — | Logon group for message-server logon. |
| `SAP_SYSID` | conditional | — | System ID for message-server logon. |
| `SAP_SNC_MODE` | no | — | `1` to enable SNC. |
| `SAP_SNC_PARTNERNAME` | no | — | SNC partner name. |
| `SAP_SNC_LIB` | no | — | SNC library path, such as `sapcrypto.dll`. |
| `SAP_SNC_QOP` | no | — | SNC quality of protection agreed with SAP Basis. |
| `SAP_MCP_LOG_DIR` | no | `%APPDATA%\SapAbapProject\logs` | Where NLog writes the rolling log file. |
| `SAP_ALLOW_WRITE` | no | off | `1` or `true` registers the repository write tools (`sap_create_program`, `sap_update_source`, ...). Any other value, or unset, leaves them out of `tools/list`. `sap_execute_rfc` is not affected. |

## Running locally

```powershell
dotnet run --project src/SapAbapProject.McpServer
```

You won't see anything on stdout — that's normal: stdout is reserved for the MCP
JSON-RPC frames. Diagnostics go to stderr and to the rolling log file under
`%APPDATA%\SapAbapProject\logs\sap-mcp-<host>-<client>.log`.

## Installing from NuGet

The server ships as the NuGet package `SapAbapProject.McpServer` with package type
`McpServer` and an embedded `.mcp/server.json`, so MCP-aware clients (VS Code,
Visual Studio) can discover it and start it with `dnx`:

```json
{
  "mcpServers": {
    "sap-abap": {
      "command": "dnx",
      "args": ["SapAbapProject.McpServer@1.1.0", "--yes"],
      "env": {
        "SAP_RFC_SDK_PATH": "C:/SAP/nwrfcsdk/lib",
        "SAP_HOST": "sap-dev.example.com",
        "SAP_USER": "DEVELOPER",
        "SAP_PASSWORD": "********",
        "SAP_CLIENT": "100"
      }
    }
  }
}
```

`dnx` comes with the .NET 10 SDK, downloads the package on first use, and caches
it. The package is also a .NET tool (`dotnet tool install -g SapAbapProject.McpServer`
gives a `sap-mcp` command). It does **not** include the SAP NetWeaver RFC SDK, which
SAP does not allow to be redistributed: each machine needs the SDK installed and
`SAP_RFC_SDK_PATH` pointing at it.

### Building and publishing the package

```powershell
dotnet pack src/SapAbapProject.McpServer -c Release -o artifacts
# Public feed:
dotnet nuget push artifacts/SapAbapProject.McpServer.1.1.0.nupkg --source https://api.nuget.org/v3/index.json --api-key <key>
# Or a private feed (Azure Artifacts, GitHub Packages, a file share):
dotnet nuget push artifacts/SapAbapProject.McpServer.1.1.0.nupkg --source <feed>
```

Bump `<Version>` in the csproj and both `version` fields in `.mcp/server.json`
together. To try a package before publishing it:
`dnx SapAbapProject.McpServer@1.1.0 --source ./artifacts --yes`.

## Wiring it into a host

### Claude Desktop (`claude_desktop_config.json`)

```json
{
  "mcpServers": {
    "sap-abap": {
      "command": "dotnet",
      "args": [
        "run",
        "--project",
        "D:/dev/SAPABAPProject/src/SapAbapProject.McpServer/SapAbapProject.McpServer.csproj",
        "--no-build"
      ],
      "env": {
        "SAP_RFC_SDK_PATH": "C:/SAP/nwrfcsdk/lib",
        "SAP_HOST": "sap-dev.example.com",
        "SAP_USER": "DEVELOPER",
        "SAP_PASSWORD": "********",
        "SAP_CLIENT": "100"
      }
    }
  }
}
```

### VS Code (`.vscode/mcp.json`)

```json
{
  "servers": {
    "sap-abap": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["run", "--project", "src/SapAbapProject.McpServer", "--no-build"],
      "env": {
        "SAP_RFC_SDK_PATH": "C:/SAP/nwrfcsdk/lib",
        "SAP_HOST": "sap-dev.example.com",
        "SAP_USER": "DEVELOPER",
        "SAP_PASSWORD": "********"
      }
    }
  }
}
```

For a less brittle setup, publish the server as a self-contained executable
(`dotnet publish -r win-x64 --self-contained -o out/`) and point `command` at
`out/sap-mcp.exe` instead of using `dotnet run`.

## Logging

NLog writes to:

- **stderr** — visible to the MCP host; useful when debugging from the host's
  output panel.
- **`%APPDATA%/SapAbapProject/logs/sap-mcp-<host>-<client>.log`** — rolling
  file (10 MB × 5 archives), one per SAP target so that hosts running several
  instances (for example DEV and QA) don't interleave or lose lines. Each line
  carries the process id. Override the directory with `SAP_MCP_LOG_DIR`.

Every tool call is logged with a call id, its arguments (truncated to 2000
characters), its duration, and the error text the agent received.
`sap_execute_rfc` and repository write calls are logged at Warning level.

Stdout is **never** used for logs — the MCP protocol owns it.

## Troubleshooting

- **"FATAL: SAP_RFC_SDK_PATH is not set"** — set the env var and restart.
- **"SAP RFC SDK not found or incomplete"** — the directory must contain all
  five DLLs listed above.
- **Connection times out** — check `SAP_HOST`, `SAP_SYSNR`, and any SAProuter
  string. The server logs the connection target at startup.
- **`sap_get_*` reports "was not found"** — the object doesn't exist, is
  inactive, or isn't visible to the configured SAP user.
- **`RFC_LOGON_FAILURE`** — wrong `SAP_USER` / `SAP_PASSWORD`. Fix the host
  configuration instead of retrying; repeated failures can lock the SAP user.
- **The host reports that the server closed the connection** — run the
  configured command manually; a missing `sap-mcp.runtimeconfig.json` or a
  stale path to the build output (for example `net8.0` instead of `net10.0`)
  are common causes.
