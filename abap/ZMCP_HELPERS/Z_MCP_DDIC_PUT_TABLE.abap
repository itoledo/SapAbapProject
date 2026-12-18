* Wraps DDIF_TABL_PUT and DDIF_TABL_ACTIVATE (not remote-enabled) for
* the SAP MCP server. Creates or changes a structure or a transparent
* table in a local package.
  DATA: lv_name   TYPE ddobjname,
        lv_object TYPE tadir-object VALUE 'TABL',
        ls_dd02v  TYPE dd02v,
        ls_dd09l  TYPE dd09v.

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

  ls_dd02v = is_dd02v.
  ls_dd02v-tabname = lv_name.
  IF ls_dd02v-ddlanguage IS INITIAL.
    ls_dd02v-ddlanguage = sy-langu.
  ENDIF.
  ls_dd09l = is_dd09l.
  IF ls_dd09l IS NOT INITIAL.
    ls_dd09l-tabname = lv_name.
  ENDIF.
  LOOP AT it_dd03p.
    it_dd03p-tabname = lv_name.
    MODIFY it_dd03p.
  ENDLOOP.

  CALL FUNCTION 'DDIF_TABL_PUT'
    EXPORTING
      name              = lv_name
      dd02v_wa          = ls_dd02v
      dd09l_wa          = ls_dd09l
    TABLES
      dd03p_tab         = it_dd03p
      dd05m_tab         = it_dd05m
      dd08v_tab         = it_dd08v
    EXCEPTIONS
      tabl_not_found    = 1
      name_inconsistent = 2
      tabl_inconsistent = 3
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
    CALL FUNCTION 'DDIF_TABL_ACTIVATE'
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
