Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"

Name "手机同屏"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\"
InstallDirRegKey HKCU "Software\PhoneStage\DesktopInstaller" "InstallParent"
VIProductVersion "1.0.4.0"
VIAddVersionKey /LANG=2052 "ProductName" "手机同屏"
VIAddVersionKey /LANG=2052 "FileDescription" "手机同屏桌面安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "1.0.4.0"
VIAddVersionKey /LANG=2052 "ProductVersion" "1.0.4"
VIAddVersionKey /LANG=2052 "LegalCopyright" "PhoneStage"

Var InstallTarget
Var InstallParent
Var SelectedParent
Var PreviousInstallPath
Var PreviousInstallParent
Var MsiCollision

!define MUI_ICON "${BRAND}\PhoneStage.ico"
!define MUI_UNICON "${BRAND}\PhoneStage.ico"
!define MUI_DIRECTORYPAGE_TEXT_TOP "选择存放程序的上一级文件夹，安装器会自动创建「手机同屏」目录。"
!define MUI_DIRECTORYPAGE_TEXT_DESTINATION "上一级文件夹"
!define MUI_DIRECTORYPAGE_VARIABLE $SelectedParent
!define MUI_FINISHPAGE_RUN "$INSTDIR\PhoneStage.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开手机同屏"
!define MUI_ABORTWARNING
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ValidateDirectory
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Function .onInit
  SetShellVarContext current
  StrCpy $SelectedParent "$INSTDIR"
  ReadRegStr $PreviousInstallPath HKCU "Software\PhoneStage\DesktopInstaller" "InstallPath"
  ReadRegStr $PreviousInstallParent HKCU "Software\PhoneStage\DesktopInstaller" "InstallParent"
  ${If} $PreviousInstallPath != ""
  ${AndIf} $PreviousInstallParent == ""
    ${GetParent} "$PreviousInstallPath" $PreviousInstallParent
  ${EndIf}
FunctionEnd

!macro CheckMsiDirectory PATH
  ${If} ${PATH} != ""
    GetFullPathName $2 "${PATH}\."
    ${If} "$InstallTarget" == "$2"
      StrCpy $MsiCollision 1
    ${EndIf}
  ${EndIf}
!macroend

Function ValidateDirectory
  StrCpy $InstallTarget ""
  ${GetRoot} "$SelectedParent" $3
  ${If} $3 == ""
    MessageBox MB_OK|MB_ICONEXCLAMATION "请选择磁盘下的完整安装目录。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  System::Call 'kernel32::GetFullPathNameW(w "$SelectedParent\.", i ${NSIS_MAX_STRLEN}, w .r0, p 0) i .r1'
  ${If} $1 == 0
    MessageBox MB_OK|MB_ICONEXCLAMATION "无法解析安装目录。请重新选择一个文件夹。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${ElseIf} $1 >= ${NSIS_MAX_STRLEN}
    MessageBox MB_OK|MB_ICONEXCLAMATION "安装目录路径过长。请选择较短的路径。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  StrCpy $InstallParent $0
  ${GetFileName} "$InstallParent" $4
  ${If} $4 == "手机同屏"
    StrCpy $InstallTarget "$InstallParent"
    ${GetParent} "$InstallTarget" $InstallParent
  ${ElseIf} $InstallParent == "$PreviousInstallParent"
    IfFileExists "$PreviousInstallPath\Uninstall.exe" 0 +2
    StrCpy $InstallTarget "$PreviousInstallPath"
  ${EndIf}
  ${If} $InstallTarget == ""
    ${If} $InstallParent == "$3\"
      StrCpy $InstallTarget "$3\手机同屏"
    ${Else}
      StrCpy $InstallTarget "$InstallParent\手机同屏"
    ${EndIf}
  ${EndIf}
  ReadRegStr $0 HKCU "Software\PhoneStage" "InstallPath"
  ReadRegStr $1 HKLM "Software\PhoneStage" "InstallPath"
  StrCpy $MsiCollision 0
  !insertmacro CheckMsiDirectory $0
  !insertmacro CheckMsiDirectory $1
  ${If} $MsiCollision == 1
    ${If} $InstallParent == "$3\"
      StrCpy $InstallTarget "$3\手机同屏桌面版"
    ${Else}
      StrCpy $InstallTarget "$InstallParent\手机同屏桌面版"
    ${EndIf}
    StrCpy $MsiCollision 0
    !insertmacro CheckMsiDirectory $0
    !insertmacro CheckMsiDirectory $1
    ${If} $MsiCollision == 1
      MessageBox MB_OK|MB_ICONEXCLAMATION "这一级目录下已有 MSI 版使用的程序文件夹，请另选上一级目录。" /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
  ${EndIf}
FunctionEnd

Section "手机同屏"
  Call ValidateDirectory
  StrCpy $INSTDIR $InstallTarget
  SetOutPath "$INSTDIR"
  ClearErrors
  GetTempFileName $0 "$INSTDIR"
  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONEXCLAMATION "无法写入所选目录。请选择可写的文件夹后再安装。" /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  Delete "$0"

  File "${PAYLOAD}\PhoneStage.exe"
  File "${PAYLOAD}\开始使用.txt"
  SetOutPath "$INSTDIR\安装包"
  File "${PAYLOAD}\ScreenStream-4.5.2.apk"
  File "${PAYLOAD}\ScreenStream-LICENSE.txt"
  SetOutPath "$INSTDIR\adb"
  File "${PAYLOAD}\adb.exe"
  File "${PAYLOAD}\AdbWinApi.dll"
  File "${PAYLOAD}\AdbWinUsbApi.dll"
  File "${PAYLOAD}\NOTICE.txt"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\PhoneStage\DesktopInstaller" "InstallPath" "$INSTDIR"
  WriteRegStr HKCU "Software\PhoneStage\DesktopInstaller" "InstallParent" "$InstallParent"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "DisplayName" "手机同屏（桌面版）"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "DisplayVersion" "1.0.4"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "Publisher" "PhoneStage"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "DisplayIcon" "$INSTDIR\PhoneStage.exe,0"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop" "NoRepair" 1
  CreateDirectory "$SMPROGRAMS\手机同屏桌面版"
  CreateShortCut "$SMPROGRAMS\手机同屏桌面版\手机同屏.lnk" "$INSTDIR\PhoneStage.exe"
  CreateShortCut "$DESKTOP\手机同屏桌面版.lnk" "$INSTDIR\PhoneStage.exe"
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  Delete "$DESKTOP\手机同屏桌面版.lnk"
  Delete "$SMPROGRAMS\手机同屏桌面版\手机同屏.lnk"
  RMDir "$SMPROGRAMS\手机同屏桌面版"
  Delete "$INSTDIR\开始使用.txt"
  Delete "$INSTDIR\安装包\ScreenStream-4.5.2.apk"
  Delete "$INSTDIR\安装包\ScreenStream-LICENSE.txt"
  RMDir "$INSTDIR\安装包"
  Delete "$INSTDIR\adb\adb.exe"
  Delete "$INSTDIR\adb\AdbWinApi.dll"
  Delete "$INSTDIR\adb\AdbWinUsbApi.dll"
  Delete "$INSTDIR\adb\NOTICE.txt"
  RMDir "$INSTDIR\adb"
  Delete "$INSTDIR\PhoneStage.exe"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "Software\PhoneStage\DesktopInstaller"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneStageDesktop"
SectionEnd
