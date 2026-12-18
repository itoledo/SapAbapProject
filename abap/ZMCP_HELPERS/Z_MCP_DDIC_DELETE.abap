* Wraps RS_DD_DELETE_OBJ (not remote-enabled) for the SAP MCP server.
* Deletes a domain, data element, table/structure or table type.
  DATA: lv_name   TYPE rsedd0-ddobjname,
        lv_type   TYPE rsedd0-ddobjtype,
        lv_object TYPE tadir-object,
        lv_devc   TYPE devclass VALUE '$TMP'.

  lv_name = iv_name.
  TRANSLATE lv_name TO UPPER CASE.
  lv_object = iv_object.
  TRANSLATE lv_object TO UPPER CASE.
  PERFORM check_customer_name USING lv_name
                           CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  CASE lv_object.
    WHEN 'DOMA'.
      lv_type = 'D'.
    WHEN 'DTEL'.
      lv_type = 'E'.
    WHEN 'TABL'.
      lv_type = 'T'.
    WHEN 'TTYP'.
      lv_type = 'A'.
    WHEN OTHERS.
      ev_subrc = 95.
      ev_message = 'Object type must be DOMA, DTEL, TABL or TTYP'.
      RETURN.
  ENDCASE.

  PERFORM ensure_tadir USING lv_object lv_name lv_devc
                    CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  CALL FUNCTION 'RS_DD_DELETE_OBJ'
    EXPORTING
      no_ask               = 'X'
      objname              = lv_name
      objtype              = lv_type
      no_ask_delete_append = 'X'
    EXCEPTIONS
      not_executed         = 1
      object_not_found     = 2
      object_not_specified = 3
      permission_failure   = 4
      dialog_needed        = 5
      error_message        = 6
      OTHERS               = 7.
  ev_subrc = sy-subrc.
  IF ev_subrc <> 0.
    PERFORM set_message CHANGING ev_message.
  ENDIF.
