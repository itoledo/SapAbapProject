* Wraps RS_FUNCTION_POOL_DELETE (not remote-enabled) for the SAP MCP
* server. Deletes the group together with its function modules.
  DATA: lv_area   TYPE rs38l-area,
        lv_found  TYPE rs38l-area,
        lv_object TYPE tadir-object VALUE 'FUGR',
        lv_devc   TYPE devclass VALUE '$TMP'.

  lv_area = iv_area.
  TRANSLATE lv_area TO UPPER CASE.
  PERFORM check_customer_name USING lv_area
                           CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.
  IF lv_area = 'ZMCP_HELPERS'.
    ev_subrc = 96.
    ev_message = 'The helper group cannot modify itself'.
    RETURN.
  ENDIF.

  SELECT SINGLE area FROM tlibg INTO lv_found
    WHERE area = lv_area.
  IF sy-subrc <> 0.
    ev_subrc = 2.
    ev_message = 'Function group does not exist'.
    RETURN.
  ENDIF.

  PERFORM ensure_tadir USING lv_object lv_area lv_devc
                    CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  CALL FUNCTION 'RS_FUNCTION_POOL_DELETE'
    EXPORTING
      area                   = lv_area
      suppress_popups        = 'X'
      skip_progress_ind      = 'X'
    EXCEPTIONS
      canceled_in_corr       = 1
      enqueue_system_failure = 2
      function_exist         = 3
      not_executed           = 4
      no_modify_permission   = 5
      no_show_permission     = 6
      permission_failure     = 7
      pool_not_exist         = 8
      cancelled              = 9
      error_message          = 10
      OTHERS                 = 11.
  ev_subrc = sy-subrc.
  IF ev_subrc <> 0.
    PERFORM set_message CHANGING ev_message.
  ENDIF.
