Unicode true
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!define APP "CloudCore NetFlow Monitor"
!define BIN "CloudCoreNetFlow.exe"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\CloudCoreNetFlowMonitor"
Name "${APP}"
OutFile "${ROOT}\Setup.exe"
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\CloudCore NetFlow Monitor"
SetCompressor /SOLID lzma
SetDateSave off
SetOverwrite on
AutoCloseWindow true
ShowInstDetails nevershow
Icon "${ROOT}\monitor.ico"
UninstallIcon "${ROOT}\monitor.ico"
BrandingText "${PUBLISHER}"
VIProductVersion "${VERSION}.0"
VIFileVersion "${VERSION}.0"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "FileDescription" "${APP} Setup"
VIAddVersionKey /LANG=1033 "ProductName" "${APP}"
VIAddVersionKey /LANG=1033 "OriginalFilename" "Setup.exe"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright ${PUBLISHER}"
VIAddVersionKey /LANG=1033 "Company" "${PUBLISHER}"
VIAddVersionKey /LANG=1033 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=1033 "Publisher" "${PUBLISHER}"
VIAddVersionKey /LANG=1033 "Manufacturer" "${PUBLISHER}"
VIAddVersionKey /LANG=1033 "Authors" "${PUBLISHER}"
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Section "Monitor"
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  IfFileExists "$INSTDIR\${BIN}" 0 copyfiles
  ClearErrors
  Delete "$INSTDIR\${BIN}"
  IfErrors 0 copyfiles
  MessageBox MB_OK|MB_ICONEXCLAMATION "Quit the monitor in the dashboard and run Setup again." /SD IDOK
  SetErrorLevel 2
  Abort
  copyfiles:
  File "${ROOT}\${BIN}"
  File "${ROOT}\NOTICE.txt"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortCut "$DESKTOP\${APP}.lnk" "$INSTDIR\${BIN}"
  CreateShortCut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${BIN}"
  WriteRegStr HKCU "${KEY}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKCU "${KEY}" "URLInfoAbout" "${WEBSITE}"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\${BIN}"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
  IfSilent done
  Exec '"$INSTDIR\${BIN}"'
  done:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ClearErrors
  Delete "$INSTDIR\${BIN}"
  IfErrors 0 uninstall
  MessageBox MB_OK|MB_ICONEXCLAMATION "Quit the monitor in the dashboard before uninstalling." /SD IDOK
  SetErrorLevel 2
  Abort
  uninstall:
  Delete "$INSTDIR\NOTICE.txt"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$DESKTOP\${APP}.lnk"
  Delete "$SMPROGRAMS\${APP}.lnk"
  DeleteRegKey HKCU "${KEY}"
  RMDir "$INSTDIR"
SectionEnd
