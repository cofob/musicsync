Unicode true
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor /SOLID lzma
SetCompressorDictSize 32
SetDatablockOptimize on
SetOverwrite on
CRCCheck on
ShowInstDetails nevershow
ShowUninstDetails nevershow

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
!include "${PAYLOAD}"

!define PRODUCT "MusicSync"
!define APP_PATH "$LOCALAPPDATA\Programs\MusicSync"
!define REMOVE_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MusicSync"
!define PROTOCOL_KEY "Software\Classes\musicsync"
!define APP_MENU "$SMPROGRAMS\MusicSync"
Name "${PRODUCT}"
OutFile "${OUTPUT_FILE}"
InstallDir "${APP_PATH}"
BrandingText "MusicSync  ·  Windows x64"
VIProductVersion "${APP_VERSION}"
VIAddVersionKey "ProductName" "MusicSync"
VIAddVersionKey "FileDescription" "MusicSync Setup for Windows x64"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "LegalCopyright" "cofob.dev"
!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "MusicSync"
!define MUI_WELCOMEPAGE_TEXT "$(Welcome)"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\MusicSync.exe"
!define MUI_FINISHPAGE_SHOWREADME
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION DesktopShortcut
!define MUI_FINISHPAGE_SHOWREADME_TEXT "$(Desktop)"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!define MUI_FINISHPAGE_TEXT "$(Installed)"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Russian"

LangString Welcome ${LANG_ENGLISH} "Listen to your Navidrome or OpenSubsonic library on Windows.$\r$\n$\r$\nMusicSync will install for your account in $INSTDIR. The Start menu includes a separate shortcut for the public Navidrome demo.$\r$\n$\r$\nClose MusicSync before updating."
LangString Welcome ${LANG_RUSSIAN} "Слушайте музыку с сервера Navidrome или OpenSubsonic в Windows.$\r$\n$\r$\nMusicSync установится для вашей учётной записи в папку $INSTDIR. В меню «Пуск» появится отдельный ярлык для публичного демо Navidrome.$\r$\n$\r$\nПеред обновлением закройте MusicSync."
LangString Installed ${LANG_ENGLISH} "MusicSync is ready. Open it to connect your server or use MusicSync – Navidrome Demo from the Start menu."
LangString Installed ${LANG_RUSSIAN} "MusicSync установлен. Подключите свой сервер или выберите «MusicSync – Navidrome Demo» в меню «Пуск»."
LangString Desktop ${LANG_ENGLISH} "Create a desktop shortcut"
LangString Desktop ${LANG_RUSSIAN} "Создать ярлык на рабочем столе"
LangString Unsupported ${LANG_ENGLISH} "MusicSync requires Windows 11 x64, build 22621 or later."
LangString Unsupported ${LANG_RUSSIAN} "Требуется Windows 11 x64, сборка 22621 или новее."
LangString OpenApp ${LANG_ENGLISH} "Close MusicSync and try again."
LangString OpenApp ${LANG_RUSSIAN} "Закройте MusicSync и повторите попытку."
LangString Conflict ${LANG_ENGLISH} "The destination already contains files from another installation."
LangString Conflict ${LANG_RUSSIAN} "В выбранной папке уже есть файлы другой установки."

Var Portable
Function .onInit
  SetShellVarContext current
  SetRegView 64
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastBuild} 22621
    MessageBox MB_ICONSTOP|MB_OK "$(Unsupported)" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  ; An explicit portable extraction uses no registry entries or shortcuts.
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/PORTABLE" $1
  ${If} ${Errors}
    StrCpy $Portable 0
    StrCpy $INSTDIR "${APP_PATH}"
  ${Else}
    StrCpy $Portable 1
    ${If} $INSTDIR == "${APP_PATH}"
      StrCpy $INSTDIR "$EXEDIR\MusicSync-Portable"
    ${EndIf}
  ${EndIf}
  IfFileExists "$INSTDIR\MusicSync.install" existing
  ; An empty directory is fine. Never merge with a different installation.
  FindFirst $0 $1 "$INSTDIR\*"
  ${DoWhile} $1 != ""
    ${If} $1 != "."
    ${AndIf} $1 != ".."
      FindClose $0
      Goto conflict
    ${EndIf}
    FindNext $0 $1
  ${Loop}
  FindClose $0
  Return
  existing:
    ReadINIStr $0 "$INSTDIR\MusicSync.install" "MusicSync" "Portable"
    StrCmp $0 $Portable ready
  conflict:
    MessageBox MB_ICONSTOP|MB_OK "$(Conflict)" /SD IDOK
    SetErrorLevel 2
    Abort
  ready:
FunctionEnd

!macro CheckClosed
  IfFileExists "$INSTDIR\MusicSync.exe" 0 done
  retry:
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\MusicSync.exe", i 0x40000000, i 0, p 0, i 3, i 0, p 0) p.r0'
    ${If} $0 == -1
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(OpenApp)" /SD IDCANCEL IDRETRY retry
      SetErrorLevel 3
      Abort
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
  done:
!macroend

Section "MusicSync"
  !insertmacro CheckClosed
  SetOutPath "$INSTDIR"
  ClearErrors
  WriteINIStr "$INSTDIR\MusicSync.install" "MusicSync" "Portable" "$Portable"
  IfErrors 0 +3
    SetErrorLevel 4
    Abort
  !insertmacro InstallFiles
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ${If} $Portable == 0
    CreateDirectory "${APP_MENU}"
    CreateShortcut "${APP_MENU}\MusicSync.lnk" "$INSTDIR\MusicSync.exe" "" "$INSTDIR\MusicSync.ico"
    CreateShortcut "${APP_MENU}\MusicSync – Navidrome Demo.lnk" "$INSTDIR\MusicSync.exe" "--public-demo" "$INSTDIR\MusicSync.ico"
    WriteRegStr HKCU "${REMOVE_KEY}" "DisplayName" "MusicSync"
    WriteRegStr HKCU "${REMOVE_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${REMOVE_KEY}" "Publisher" "cofob.dev"
    WriteRegStr HKCU "${REMOVE_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${REMOVE_KEY}" "DisplayIcon" "$INSTDIR\MusicSync.ico"
    WriteRegStr HKCU "${REMOVE_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${REMOVE_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKCU "${REMOVE_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${REMOVE_KEY}" "NoRepair" 1
    WriteRegDWORD HKCU "${REMOVE_KEY}" "EstimatedSize" ${APP_KB}
    ReadRegStr $0 HKCR "musicsync\shell\open\command" ""
    ${If} $0 == ""
      WriteRegStr HKCU "${PROTOCOL_KEY}" "" "URL:MusicSync"
      WriteRegStr HKCU "${PROTOCOL_KEY}" "URL Protocol" ""
      WriteRegStr HKCU "${PROTOCOL_KEY}\DefaultIcon" "" "$INSTDIR\MusicSync.ico"
      WriteRegStr HKCU "${PROTOCOL_KEY}\shell\open\command" "" '"$INSTDIR\MusicSync.exe" "%1"'
    ${EndIf}
  ${EndIf}
SectionEnd

Function DesktopShortcut
  ${If} $Portable == 0
    CreateShortcut "$DESKTOP\MusicSync.lnk" "$INSTDIR\MusicSync.exe" "" "$INSTDIR\MusicSync.ico"
    WriteINIStr "$INSTDIR\MusicSync.install" "MusicSync" "Desktop" "1"
  ${EndIf}
FunctionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  IfFileExists "$INSTDIR\MusicSync.install" valid
    SetErrorLevel 2
    Abort
  valid:
  !insertmacro CheckClosed
  ReadRegStr $0 HKCU "${REMOVE_KEY}" "InstallLocation"
  ${If} $0 == $INSTDIR
    ReadINIStr $0 "$INSTDIR\MusicSync.install" "MusicSync" "Desktop"
    ${If} $0 == 1
      Delete "$DESKTOP\MusicSync.lnk"
    ${EndIf}
    Delete "${APP_MENU}\MusicSync.lnk"
    Delete "${APP_MENU}\MusicSync – Navidrome Demo.lnk"
    RMDir "${APP_MENU}"
    ReadRegStr $0 HKCU "${PROTOCOL_KEY}\shell\open\command" ""
    ${If} $0 == '"$INSTDIR\MusicSync.exe" "%1"'
      DeleteRegKey HKCU "${PROTOCOL_KEY}"
    ${EndIf}
    DeleteRegKey HKCU "${REMOVE_KEY}"
  ${EndIf}
  !insertmacro RemoveFiles
  Delete "$INSTDIR\MusicSync.install"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
