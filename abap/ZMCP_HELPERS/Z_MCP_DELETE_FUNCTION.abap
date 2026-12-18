* Wraps FUNCTION_DELETE (not remote-enabled) for the SAP MCP server.
* To change an interface: delete the module, then re-create it with
* RPY_FUNCTIONMODULE_INSERT.
  DATA: lv_name   TYPE rs38l-name,
        lv_pname  TYPE tfdir-pname,
        lv_area   TYPE rs38l-area,
        lv_object TYPE tadir-object VALUE 'FUGR',
        lv_devc   TYPE devclass VALUE '$TMP'.

  lv_name = iv_funcname.
  TRANSLATE lv_name TO UPPER CASE.
  PERFORM check_customer_name USING lv_name
                           CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  SELECT SINGLE pname FROM tfdir INTO lv_pname
    WHERE funcname = lv_name.
  IF sy-subrc <> 0.
    ev_subrc = 2.
    ev_message = 'Function module does not exist'.
    RETURN.
  ENDIF.
  lv_area = lv_pname+4.
  IF lv_area = 'ZMCP_HELPERS'.
    ev_subrc = 96.
    ev_message = 'The helper group cannot modify itself'.
    RETURN.
  ENDIF.

  PERFORM ensure_tadir USING lv_object lv_area lv_devc
                    CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  CALL FUNCTION 'FUNCTION_DELETE'
    EXPORTING
      funcname                 = lv_name
      suppress_success_message = 'X'
    EXCEPTIONS
      error_message            = 1
      OTHERS                   = 2.
  ev_subrc = sy-subrc.
  IF ev_subrc <> 0.
    PERFORM set_message CHANGING ev_message.
  ENDIF.
