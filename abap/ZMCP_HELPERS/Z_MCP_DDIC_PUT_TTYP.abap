* Wraps DDIF_TTYP_PUT and DDIF_TTYP_ACTIVATE (not remote-enabled) for
* the SAP MCP server. Creates or changes a table type in a local
* package.
  DATA: lv_name   TYPE ddobjname,
        lv_object TYPE tadir-object VALUE 'TTYP',
        ls_dd40v  TYPE dd40v.

  CLEAR ev_activation_rc.
  lv_name = iv_name.
  TRANSLATE lv_name TO UPPER CASE.
  PERFORM check_customer_name USING lv_name
                           CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.
  PERFORM ensure_tadir USING lv_object lv_name iv_devclass
                    CHANGING ev_subrc ev_message.
  IF ev_subrc <> 0.
    RETURN.
  ENDIF.

  ls_dd40v = is_dd40v.
  ls_dd40v-typename = lv_name.
  IF ls_dd40v-ddlanguage IS INITIAL.
    ls_dd40v-ddlanguage = sy-langu.
  ENDIF.
  LOOP AT it_dd42v.
    it_dd42v-typename = lv_name.
    MODIFY it_dd42v.
  ENDLOOP.
  LOOP AT it_dd43v.
    it_dd43v-typename = lv_name.
    MODIFY it_dd43v.
  ENDLOOP.

  CALL FUNCTION 'DDIF_TTYP_PUT'
    EXPORTING
      name              = lv_name
      dd40v_wa          = ls_dd40v
    TABLES
      dd42v_tab         = it_dd42v
      dd43v_tab         = it_dd43v
    EXCEPTIONS
      ttyp_not_found    = 1
      name_inconsistent = 2
      ttyp_inconsistent = 3
      put_failure       = 4
      put_refused       = 5
      error_message     = 6
      OTHERS            = 7.
  IF sy-subrc <> 0.
    ev_subrc = sy-subrc.
    PERFORM set_message CHANGING ev_message.
    RETURN.
  ENDIF.

  IF iv_activate = 'X'.
    CALL FUNCTION 'DDIF_TTYP_ACTIVATE'
      EXPORTING
        name          = lv_name
      IMPORTING
        rc            = ev_activation_rc
      EXCEPTIONS
        not_found     = 1
        put_failure   = 2
        error_message = 3
        OTHERS        = 4.
    IF sy-subrc <> 0.
      ev_subrc = 30 + sy-subrc.
      PERFORM set_message CHANGING ev_message.
    ELSEIF ev_activation_rc > 4.
      ev_subrc = 40.
      ev_message = 'Activation failed; check the object in SE11'.
    ENDIF.
  ENDIF.
