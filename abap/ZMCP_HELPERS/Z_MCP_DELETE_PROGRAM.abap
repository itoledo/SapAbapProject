* Wraps RS_DELETE_PROGRAM (not remote-enabled) for the SAP MCP server.
  DATA: lv_program TYPE syrepid,
        lv_found   TYPE syrepid,
        lv_object  TYPE tadir-object VALUE 'PROG',
        lv_devc    TYPE devclass VALUE '$TMP'.

  lv_program = iv_program.
  TRANSLATE lv_program TO UPPER CASE.
  PERFORM check_customer_name USING lv_program
                           CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  SELECT SINGLE name FROM trdir INTO lv_found
    WHERE name = lv_program.
  IF sy-subrc <> 0.
    ev_subrc = 2.
    ev_message = 'Program does not exist'.
    RETURN.
  ENDIF.

  PERFORM ensure_tadir USING lv_object lv_program lv_devc
                    CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  CALL FUNCTION 'RS_DELETE_PROGRAM'
    EXPORTING
      program                    = lv_program
      suppress_popup             = 'X'
      mass_delete_call           = 'X'
      force_delete_used_includes = 'X'
    EXCEPTIONS
      enqueue_lock               = 1
      object_not_found           = 2
      permission_failure         = 3
      reject_deletion            = 4
      error_message              = 5
      OTHERS                     = 6.
  ev_subrc = sy-subrc.
  IF ev_subrc <> 0.
    PERFORM set_message CHANGING ev_message.
  ENDIF.
