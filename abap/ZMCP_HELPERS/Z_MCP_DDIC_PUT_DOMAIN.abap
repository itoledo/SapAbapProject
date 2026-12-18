* Wraps DDIF_DOMA_PUT and DDIF_DOMA_ACTIVATE (not remote-enabled) for
* the SAP MCP server. Creates or changes a domain in a local package.
  DATA: lv_name   TYPE ddobjname,
        lv_object TYPE tadir-object VALUE 'DOMA',
        ls_dd01v  TYPE dd01v.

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

  ls_dd01v = is_dd01v.
  ls_dd01v-domname = lv_name.
  IF ls_dd01v-ddlanguage IS INITIAL.
    ls_dd01v-ddlanguage = sy-langu.
  ENDIF.
  LOOP AT it_dd07v.
    it_dd07v-domname = lv_name.
    MODIFY it_dd07v.
  ENDLOOP.

  CALL FUNCTION 'DDIF_DOMA_PUT'
    EXPORTING
      name              = lv_name
      dd01v_wa          = ls_dd01v
    TABLES
      dd07v_tab         = it_dd07v
    EXCEPTIONS
      doma_not_found    = 1
      name_inconsistent = 2
      doma_inconsistent = 3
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
    CALL FUNCTION 'DDIF_DOMA_ACTIVATE'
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
