; ProCntrl SL installer. Build with scripts\Build-Installers.ps1.
;
; Silent install examples (Intune Win32 app, SCCM, scripts):
;   ProCntrlSL-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLIENTID=<guid> /TENANTID=contoso.onmicrosoft.com /APPUNIQUENAME=<prefix>_procntrlsl
;   ProCntrlSL-Setup-1.0.0.exe /VERYSILENT /CURRENTUSER          (per-user, no admin rights)
; Optional: /CLOUD=GCC|USG|DOD|China  /AUTOSIGNIN=1  /LOG="C:\Temp\procntrl-setup.log"
; Uninstall: "%ProgramFiles%\ProCntrl SL\unins000.exe" /VERYSILENT

#define AppName "ProCntrl SL"
#define AppExe "ProCntrl SL.exe"
#define AppKey "ProCntrlSL"
; Never change: it ties upgrades and uninstall to earlier versions.
#define AppGuid "{{C4AA24AC-BD83-47AC-B6EC-8001E600128C}"
#define AppUserModelId "PowerPlatformHarness.ModelDriven"
#define AppIcon "..\src\Harness.ModelDriven\Assets\modeldriven.ico"
#define SetupBaseName "ProCntrlSL-Setup"
#define AskUniqueName

#include "Common.iss"
