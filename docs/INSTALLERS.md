# Installers

Each app has its own setup program, built with [Inno Setup](https://jrsoftware.org/isinfo.php)
(free, including for commercial use):

| App | Setup file | Installs to (per machine) | Start menu |
|---|---|---|---|
| ProCntrl SL | `ProCntrlSL-Setup-<version>.exe` | `C:\Program Files\ProCntrl SL` | ProCntrl SL |
| Code Apps | `CodeApps-Setup-<version>.exe` | `C:\Program Files\Code Apps` | Code Apps |

The apps are published **self-contained**, so target PCs don't need .NET. They do need the
Microsoft Edge WebView2 Runtime, which Windows 11 and current Windows 10 already have; setup
warns if it's missing.

## Build

```powershell
winget install --id JRSoftware.InnoSetup --exact   # once
./scripts/Build-Installers.ps1                     # both apps → out\installers
./scripts/Build-Installers.ps1 -App ProCntrlSL -Version 1.2.0
```

The version defaults to `<Version>` in `Directory.Build.props`. Raise it for each release; setup
upgrades an existing install in place (same app id), keeping its settings.

**Code signing.** Unsigned setups work, but Windows SmartScreen warns when they're downloaded.
Sign the app and the setup with your organisation's certificate:

```powershell
./scripts/Build-Installers.ps1 -SignCommand 'signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /sha1 <thumbprint> $f'
```

## Install

Double-click the setup. It asks for:

1. **Who to install for**: everyone (Program Files, needs admin) or just me (no admin rights).
2. **Desktop shortcut** (optional). Code Apps also offers **Local development**, off by default,
   for people who build code apps (needs Node.js).
3. **Microsoft sign-in**: the app registration's client id and tenant, and for ProCntrl SL the
   app's unique name. Leave them empty if Intune or Group Policy sets them, or to use
   `appsettings.json`.

### Silent install (Intune, SCCM, scripts)

```powershell
ProCntrlSL-Setup-1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLIENTID=<client-id> /TENANTID=contoso.onmicrosoft.com /APPUNIQUENAME=<prefix>_procntrlsl
CodeApps-Setup-1.0.0.exe   /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLIENTID=<client-id> /TENANTID=contoso.onmicrosoft.com
```

| Switch | Effect |
|---|---|
| `/CLIENTID=` | Application (client) id of the app registration (must be a GUID, otherwise setup exits with code 1) |
| `/TENANTID=` | Tenant id or domain |
| `/APPUNIQUENAME=` | ProCntrl SL only: the model-driven app's unique name |
| `/CLOUD=` | `GCC`, `USG`, `DOD` or `China` (default Commercial) |
| `/AUTOSIGNIN=1` | Skip the sign-in screen when the last account can sign in silently |
| `/TASKS="localdev"` | Code Apps only: turn on local development (add `,desktopicon` for a desktop shortcut) |
| `/CURRENTUSER` | Install for the current user only (no admin rights) |
| `/DIR="..."` | Install folder |
| `/LOG="C:\Temp\setup.log"` | Write a setup log |

Exit code 0 means success. Re-running setup without the sign-in switches keeps the values from
the previous install.

**Intune**: wrap the setup as a Win32 app (`IntuneWinAppUtil.exe`), use the silent command above
as the install command, and detect it with the file `%ProgramFiles%\ProCntrl SL\ProCntrl SL.exe`
(or `%ProgramFiles%\Code Apps\Harness.CodeApps.exe`).

### Uninstall

Settings → Apps, or silently:

```powershell
& "$env:ProgramFiles\ProCntrl SL\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES
& "$env:ProgramFiles\Code Apps\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES
```

Uninstall removes the program, shortcuts and the registry values setup wrote. Each user's own
data (`%LOCALAPPDATA%\PowerPlatformHarness`: token cache, cached lists, pins) stays; delete it to
reset.

## Where the settings live

Setup writes the sign-in values to the registry, and the apps read them **over**
`appsettings.json`. The apps look in this order and use the first value found:

1. `HKLM\SOFTWARE\Policies\PowerPlatformHarness\<App>` (Group Policy / Intune)
2. `HKCU\SOFTWARE\Policies\PowerPlatformHarness\<App>`
3. `HKLM\SOFTWARE\PowerPlatformHarness\<App>` (per-machine install)
4. `HKCU\SOFTWARE\PowerPlatformHarness\<App>` (per-user install)

`<App>` is `ProCntrlSL` or `CodeApps`. All values are strings (REG_SZ):

| Value | Both apps | ProCntrl SL | Code Apps |
|---|---|---|---|
| `ClientId`, `TenantId`, `Cloud` | ✓ | | |
| `AutoSignIn` (`1`/`0`) | ✓ | | |
| `AppUniqueName` | | ✓ | |
| `ShowLocalDevelopment`, `AllowDevTools` (`1`/`0`) | | | ✓ |

So IT can change the app registration later with Intune (a registry setting or a remediation
script) without reinstalling. Everything else, such as environment labels and filters, stays in
`appsettings.json` in the install folder; setup keeps an edited copy on upgrade.
