Unicode true
!include MUI2.nsh
!include LogicLib.nsh
!include x64.nsh
!include WinVer.nsh
Name "eDiscovery Archive Explorer"
OutFile "${OUTDIR}/eDiscoveryArchiveExplorer-Setup-2.0.0.exe"
InstallDir "$LOCALAPPDATA\Programs\eDiscovery Archive Explorer"
InstallDirRegKey HKCU "Software\eDiscoveryArchiveExplorer" "InstallDir"
RequestExecutionLevel user        ; per-user: no administrator rights needed
SetCompressor /SOLID lzma
!define UN "Software\Microsoft\Windows\CurrentVersion\Uninstall\eDiscoveryArchiveExplorer"
!define MUI_ICON "../src/ArmExplorer.App/app.ico"
!define MUI_UNICON "../src/ArmExplorer.App/app.ico"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\eDiscoveryArchiveExplorer.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
VIProductVersion "2.0.0.0"
VIAddVersionKey "ProductName" "eDiscovery Archive Explorer"
VIAddVersionKey "FileDescription" "eDiscovery Archive Explorer setup"
VIAddVersionKey "FileVersion" "2.0.0"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 eDiscovery Archive Explorer contributors. MIT License."
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "This application needs 64-bit Windows 10 or 11." /SD IDOK
    Abort
  ${EndIf}
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "This application needs Windows 10 or 11." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd
!macro RemoveOld KEY
  ReadRegStr $0 HKCU "Software\${KEY}" "InstallDir"
  ${If} $0 != ""
  ${AndIf} ${FileExists} "$0\Uninstall.exe"
    ExecWait '"$0\Uninstall.exe" /S _?=$0'
    Delete "$0\Uninstall.exe"
    Delete "$0\LICENSE"
    RMDir "$0"
  ${EndIf}
!macroend
Section "Application"
  ; Earlier builds used other names. Their program files are removed; archives and settings stay where they are.
  !insertmacro RemoveOld "RelativityArmExplorer"
  !insertmacro RemoveOld "ArmExplorer"
  ; Remove program files of an earlier version. Archives and settings are stored elsewhere and are kept.
  RMDir /r "$INSTDIR\runtime"
  SetOutPath "$INSTDIR"
  File /r "${APPDIR}/*"
  ; A SqlLocalDB.msi placed next to the installer is picked up for offline setup.
  IfFileExists "$EXEDIR\SqlLocalDB.msi" 0 +3
    CreateDirectory "$INSTDIR\redist"
    CopyFiles /SILENT "$EXEDIR\SqlLocalDB.msi" "$INSTDIR\redist\SqlLocalDB.msi"
  CreateShortcut "$SMPROGRAMS\eDiscovery Archive Explorer.lnk" "$INSTDIR\eDiscoveryArchiveExplorer.exe"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\eDiscoveryArchiveExplorer" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UN}" "DisplayName" "eDiscovery Archive Explorer"
  WriteRegStr HKCU "${UN}" "DisplayVersion" "2.0.0"
  WriteRegStr HKCU "${UN}" "DisplayIcon" "$INSTDIR\eDiscoveryArchiveExplorer.exe"
  WriteRegStr HKCU "${UN}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UN}" "NoModify" 1
  WriteRegDWORD HKCU "${UN}" "NoRepair" 1
SectionEnd
Section "Uninstall"
  RMDir /r "$INSTDIR\runtime"
  RMDir /r "$INSTDIR\licenses"
  RMDir /r "$INSTDIR\redist"
  Delete "$INSTDIR\*.dll"
  Delete "$INSTDIR\*.exe"
  Delete "$INSTDIR\*.json"
  Delete "$INSTDIR\*.md"
  Delete "$INSTDIR\LICENSE"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\eDiscovery Archive Explorer.lnk"
  DeleteRegKey HKCU "${UN}"
  DeleteRegKey HKCU "Software\eDiscoveryArchiveExplorer"
  MessageBox MB_ICONINFORMATION "The program was removed. Imported archives and settings were kept in:$\r$\n$LOCALAPPDATA\eDiscoveryArchiveExplorer (or ArmExplorer or RelativityArmExplorer, if you used an earlier name of this app)$\r$\n$\r$\nDelete that folder if you no longer need them." /SD IDOK
SectionEnd
