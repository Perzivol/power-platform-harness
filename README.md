# Power Platform Harness

Two Windows desktop shells that make Power Platform apps feel like local programs. Each has its
own window, taskbar icon and title bar, while the app still runs against your real
Power Platform environments.

Both start with a **Sign in with Microsoft** button. The signed-in account's own Power Platform
permissions decide what the user sees next:

| | **Code Apps** (`Harness.CodeApps.exe`) | **ProCntrl SL** (`ProCntrl SL.exe`) |
|---|---|---|
| After sign-in | Every **code app** the user can open, across every environment they can reach | Every **environment** the user can reach, since each one has a single ProCntrl SL instance |
| Opens | The chosen app in a chromeless window (Power Apps player, header hidden) | ProCntrl SL in the chosen environment, full-window |
| Also | Local development: run a code app project from a folder (`npm run dev`, live logs, HMR) | Environment badge in the title bar, Alt+E to switch, several environments side by side |

Both share a Windows 11 style shell (`Harness.Shell`): rounded corners, a custom title bar,
light and dark themes that follow Windows, Snap Layouts, and window position remembered
between runs.

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the research behind the design and the
security posture.

## Requirements

- Windows 10 1809+ or Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build
- WebView2 Runtime (already on Windows 11 and on current Windows 10)
- One Entra ID app registration, shared by both harnesses (see below)
- Code Apps local development only: Node.js 20+ and npm. The Power Apps CLI (`pa`, or legacy
  `pac`) is only needed for projects that don't use the `@microsoft/power-apps-vite` plugin.

## Build

```powershell
dotnet build PowerPlatformHarness.slnx -c Release
```

Outputs:
- `src\Harness.CodeApps\bin\Release\net10.0-windows\Harness.CodeApps.exe`
- `src\Harness.ModelDriven\bin\Release\net10.0-windows\ProCntrl SL.exe`

### Installers

```powershell
winget install --id JRSoftware.InnoSetup --exact   # once
./scripts/Build-Installers.ps1                     # → out\installers
```

This builds `ProCntrlSL-Setup-<version>.exe` and `CodeApps-Setup-<version>.exe`. Each one is
self-contained (no .NET needed on the target PC), installs per machine or per user, supports
silent install for Intune and SCCM, and can set the sign-in details at install time. See
[docs/INSTALLERS.md](docs/INSTALLERS.md).

## First-time setup (IT / app owner)

1. Create the Entra app registration once. It serves both harnesses:
   `scripts\New-HarnessAppRegistration.ps1 -TenantId <tenant> -GrantAdminConsent`, or follow
   [docs/APP-REGISTRATION.md](docs/APP-REGISTRATION.md). It adds two delegated permissions:
   - **Dataverse › user_impersonation**: find the user's environments (both harnesses) and check
     ProCntrl SL in each.
   - **Power Platform API › PowerApps.Apps.Read**: list the apps the user can open (Code Apps).
2. Give the apps the client id and tenant id, in one of three ways:
   - on the installer's **Microsoft sign-in** page, or with `/CLIENTID=` and `/TENANTID=` for a
     silent install;
   - with Intune or Group Policy registry values (see [docs/INSTALLERS.md](docs/INSTALLERS.md));
   - in the `auth` block of each harness's `appsettings.json`:

   ```jsonc
   "auth": {
     "clientId": "<application (client) id>",
     "tenantId": "<tenant id or contoso.onmicrosoft.com>",
     "useBroker": true,     // Windows broker (WAM): one-click sign-in, Conditional Access
     "autoSignIn": false    // true = skip the sign-in screen when the last account signs in silently
   }
   ```
3. Distribute the setup programs (Intune Win32 app, SCCM, or a file share).

Until `auth.clientId` is filled in, each harness shows a setup screen instead of the sign-in
button.

## Code Apps

```powershell
Harness.CodeApps.exe --demo               # offline demo: 7 environments, 14 sample code apps
Harness.CodeApps.exe                      # real tenant (needs appsettings.json)
Harness.CodeApps.exe C:\src\my-code-app   # local development: launch that project right away
```

What users see:

1. **Sign in with Microsoft** (or **Continue as …** for the last account; "Use a different
   account" opens the account picker).
2. The harness finds every environment the user is a member of and asks the Power Platform API
   which apps the user can open in each, all in parallel. Apps appear as each environment answers.
3. The list shows only **code apps** (`catalog.appTypes`), grouped by environment, with search,
   an environment filter, **Pinned**, **Recent** and "Jump back in". Environments the user can't
   list are reported in a banner, not as errors.
4. Click an app to open it in the window (Ctrl+click or the ⧉ button for a new window). The title
   bar shows the environment badge; **All apps** goes back to the list.

Settings in `appsettings.json` → `catalog`:

| Setting | Effect |
|---|---|
| `appTypes: ["CodeApp"]` | App types to list. `[]` lists every app the user can open (canvas too) |
| `includeEnvironments` / `excludeEnvironments` | Limit by environment id, unique name, URL name or host |
| `extraEnvironmentIds` | Environments without Dataverse, which discovery doesn't return |
| `cloud` | `Commercial`, `GCC`, `USG` (GCC High), `DOD`, `China` |
| `powerPlatformApi` | Override the Power Platform API host (sovereign clouds) |
| `hideNavBar` | Hide the Power Apps header so apps look native (default `true`) |

**Local development** (account menu → Local development, or pass a folder): pick a code app
project, **Launch** runs `npm install` (first time), then `npm run dev`, and opens the Local
Play URL in the window with live logs, Reload (F5), DevTools (F12) and Stop. Hide it for
end users with `shell.showLocalDevelopment: false`.

## ProCntrl SL

```powershell
& ".\ProCntrl SL.exe" --demo               # offline demo: 24 environments, mock app
& ".\ProCntrl SL.exe"                      # real tenant (needs appsettings.json)
& ".\ProCntrl SL.exe" --env contosoemea    # open one environment directly (after sign-in)
```

In `appsettings.json` set `app.uniqueName` to ProCntrl SL's unique name (Power Apps → app →
Properties, including the publisher prefix). Optionally `discovery.organizationTypes: [0]`
for production only, and `environments` for friendly labels, colours and groups.

What users see:

1. **Sign in with Microsoft** (or **Continue as …**).
2. **Environment menu**: every environment the user is a member of. ProCntrl SL has one instance
   per environment, so each card opens it. Each card is checked in the background (the app is
   there and the user can reach it); environments without access are greyed out, or hidden with
   `discovery.hideUnavailable: true`. Search, pinning, groups and "continue where you left off".
3. ProCntrl SL opens full-window, with the environment name as a coloured badge in the title bar.
   Click the badge or press **Alt+E** to switch. **Ctrl+Enter** opens an environment in a new
   window, so people with access to several can work side by side.

Keyboard in the menu: arrows to move, Enter to open, Ctrl+Enter new window, `/` search,
Ctrl+R refresh, Esc back to the app.

## Where data is stored

`%LOCALAPPDATA%\PowerPlatformHarness\`
- `CodeApps\` DPAPI-encrypted token cache, last account, app list cache, pins and recents,
  recent projects, WebView2 profile
- `ModelDriven\` DPAPI-encrypted token cache, last account, environment cache, pins and last
  used, WebView2 profile

Demo mode uses a separate `demo\` subfolder. **Sign out** (account menu) clears the tokens,
the cached list and the WebView cookies. Delete the folder to reset everything.

## Project layout

```
src/Harness.Shell        shared window, WebView2 host, JSON bridge, Microsoft sign-in, design system
src/Harness.CodeApps     code app catalog + local development
src/Harness.ModelDriven  ProCntrl SL host + environment picker
installer/               Inno Setup scripts for both setup programs
docs/                    architecture, app registration, installers
scripts/                 app registration, installer build, icon generator
```
