*----------------------------------------------------------------------*
***INCLUDE ZMCP_HELPERS_F01.
*----------------------------------------------------------------------*
* Shared subroutines of function group ZMCP_HELPERS (SAP MCP server).
* The helpers only touch customer objects (Z*/Y*) in local packages ($*),
* so SAP never has to ask for a package or a transport request.

FORM CHECK_CUSTOMER_NAME USING IV_NAME TYPE CSEQUENCE
                      CHANGING CV_SUBRC TYPE SYSUBRC
                               CV_MESSAGE TYPE BAPI_MSG.
  CLEAR: CV_SUBRC, CV_MESSAGE.
  IF IV_NAME IS INITIAL
     OR ( IV_NAME(1) <> 'Z' AND IV_NAME(1) <> 'Y' ).
    CV_SUBRC = 99.
    CV_MESSAGE = 'Only Z*/Y* objects are allowed'.
  ENDIF.
ENDFORM.

FORM SET_MESSAGE CHANGING CV_MESSAGE TYPE BAPI_MSG.
  IF SY-MSGID IS NOT INITIAL.
    MESSAGE ID SY-MSGID TYPE 'S' NUMBER SY-MSGNO
      WITH SY-MSGV1 SY-MSGV2 SY-MSGV3 SY-MSGV4
      INTO CV_MESSAGE.
  ELSE.
    CV_MESSAGE = 'Call failed without a message'.
  ENDIF.
ENDFORM.

* Makes sure the object has a directory entry in a local package.
* Without one, SAP opens the package dialog, which dumps over RFC.
FORM ENSURE_TADIR USING IV_OBJECT TYPE TADIR-OBJECT
                        IV_NAME TYPE CSEQUENCE
                        IV_DEVCLASS TYPE DEVCLASS
               CHANGING CV_SUBRC TYPE SYSUBRC
                        CV_MESSAGE TYPE BAPI_MSG.
  DATA: LV_PGMID TYPE TADIR-PGMID VALUE 'R3TR',
        LV_NAME  TYPE TADIR-OBJ_NAME,
        LV_DEVC  TYPE TADIR-DEVCLASS.

  CLEAR: CV_SUBRC, CV_MESSAGE.
  LV_NAME = IV_NAME.
  SELECT SINGLE DEVCLASS FROM TADIR INTO LV_DEVC
    WHERE PGMID = LV_PGMID
      AND OBJECT = IV_OBJECT
      AND OBJ_NAME = LV_NAME.
  IF SY-SUBRC = 0.
    IF LV_DEVC IS INITIAL OR LV_DEVC(1) <> '$'.
      CV_SUBRC = 98.
      CV_MESSAGE = 'Object is not in a local package ($*)'.
    ENDIF.
    RETURN.
  ENDIF.

  IF IV_DEVCLASS IS INITIAL OR IV_DEVCLASS(1) <> '$'.
    CV_SUBRC = 98.
    CV_MESSAGE = 'Only local packages ($*) are supported'.
    RETURN.
  ENDIF.

  CALL FUNCTION 'TR_TADIR_INTERFACE'
    EXPORTING
      WI_TEST_MODUS       = ' '
      WI_TADIR_PGMID      = LV_PGMID
      WI_TADIR_OBJECT     = IV_OBJECT
      WI_TADIR_OBJ_NAME   = LV_NAME
      WI_TADIR_DEVCLASS   = IV_DEVCLASS
      WI_TADIR_MASTERLANG = SY-LANGU
      WI_TADIR_AUTHOR     = SY-UNAME
    EXCEPTIONS
      ERROR_MESSAGE       = 1
      OTHERS              = 2.
  IF SY-SUBRC <> 0.
    CV_SUBRC = 97.
    PERFORM SET_MESSAGE CHANGING CV_MESSAGE.
  ENDIF.
ENDFORM.
