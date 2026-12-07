; Code Apps installer. Build with scripts\Build-Installers.ps1.
;
; Silent install examples (Intune Win32 app, SCCM, scripts):
;   CodeApps-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLIENTID=<guid> /TENANTID=contoso.onmicrosoft.com
;   CodeApps-Setup-1.0.0.exe /VERYSILENT /CURRENTUSER /TASKS="localdev"   (per-user, with local development)
; Optional: /CLOUD=GCC|USG|DOD|China  /AUTOSIGNIN=1  /LOG="C:\Temp\codeapps-setup.log"
; Local development (run code app projects from a folder) is off unless the "localdev" task is chosen.
; Uninstall: "%ProgramFiles%\Code Apps\unins000.exe" /VERYSILENT

#define AppName "Code Apps"
#define AppExe "Harness.CodeApps.exe"
#define AppKey "CodeApps"
; Never change: it ties upgrades and uninstall to earlier versions.
#define AppGuid "{{C1BE91EB-B081-46E9-AF63-5DE8D1D02EDD}"
#define AppUserModelId "PowerPlatformHarness.CodeApps"
#define AppIcon "..\src\Harness.CodeApps\Assets\codeapps.ico"
#define SetupBaseName "CodeApps-Setup"
#define LocalDevTask

#include "Common.iss"
