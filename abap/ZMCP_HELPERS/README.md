# ZMCP_HELPERS function group

Remote-enabled helper function modules used by the SAP MCP server to do
things the standard remote functions cannot (delete programs, function
modules and function groups; create, change and delete DDIC objects).

The helpers only accept `Z*`/`Y*` objects in local `$*` packages, so SAP
never asks for a package or a transport request. The group refuses to
modify or delete itself.

Files:
- `functions.json`: manifest (interfaces, texts, parameter docs).
- `SAPLZMCP_HELPERS.abap`, `ZMCP_HELPERS_F01.abap`: main program and the
  include with the shared FORM routines.
- `<FUNCNAME>.abap`: function body only (the `SOURCE` of
  `RPY_FUNCTIONMODULE_INSERT`, without the `FUNCTION` line, the `*"`
  interface comment block and `ENDFUNCTION.`).

## Install order (standard remote functions)

1. `RS_FUNCTION_POOL_INSERT` with `DEVCLASS='$TMP'` and
   `SUPPRESS_CORR_CHECK=' '`.
2. `RPY_PROGRAM_INSERT` for `ZMCP_HELPERS_F01` with `PROGRAM_TYPE='I'`,
   `SUPPRESS_DIALOG='X'`, `DEVELOPMENT_CLASS='$TMP'` (do NOT use
   `RPY_INCLUDE_INSERT`, and never `TEMPORARY='X'`).
3. `RPY_INCLUDE_UPDATE` on `SAPLZMCP_HELPERS` with the main program source
   so that it includes `ZMCP_HELPERS_F01`.
4. `RPY_FUNCTIONMODULE_INSERT` per function (in manifest order) with
   `REMOTE_CALL='R'` and `SUPPRESS_CORR_CHECK=' '`.
5. Verify with `RFC_PROGRAM_CHECK_SYNTAX`.

Required authorizations for the installing user: `S_DEVELOP` and `S_RFC`.

## Uninstall

Do it manually in SE80: the group refuses to delete itself.
