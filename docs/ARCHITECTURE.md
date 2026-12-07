# Power Platform Harness — research & architecture

Two Windows desktop shells that make Power Platform apps feel like local, installed
applications while every byte of data still flows through Power Platform and Microsoft
Entra ID.

| Harness | What it hosts | Exe |
| --- | --- | --- |
| **Code Apps** | Sign in with Microsoft → every published Power Apps *code app* the user can open, across all their environments. Also runs code app projects from a local dev server | `Harness.CodeApps.exe` |
| **ProCntrl SL** | Sign in with Microsoft → every environment the user can reach (one ProCntrl SL instance per environment, 20–25 in production) → the app | `ProCntrl SL.exe` |

---

## 1. Research summary

### Code apps (Dec 2026)
* Code apps are SPAs that use the **Power Apps client library** (`@microsoft/power-apps`).
  The **Power Apps host** (`apps.powerapps.com/play/...`) owns Entra sign-in, app loading
  and the connector proxy. Your code never touches tokens.
* The current CLI is the npm-based **Power Apps CLI** (`pa`, package
  `@microsoft/power-apps-cli`). `pa app init` writes `power.config.json`
  (`environmentId`, `region`, `localAppUrl`, `connectionReferences`, ...). `pa app run`
  starts the local host; `pa app push` publishes. The older `pac code ...` commands are the
  legacy equivalent.
* The Vite template ships the `@microsoft/power-apps-vite` plugin. When `npm run dev`
  starts, the plugin prints a **Local Play** URL:
  `https://apps.powerapps.com/play/e/{environmentId}/a/local?_localAppUrl={devServer}&_localConnectionUrl={devServer}__vite_powerapps_plugin__/power.config.json`.
  The hosted player loads your local bundle in a frame and brokers connector calls.
  Sovereign clouds use other player hosts (`apps.gov.powerapps.us`, `apps.high.powerapps.us`,
  `play.apps.appsplatform.us`, `apps.powerapps.cn`).
* The **Power Platform API** "Apps - Get Apps"
  (`GET https://api.powerplatform.com/powerapps/environments/{environmentId}/apps?api-version=2022-03-01-preview`,
  delegated `PowerApps.Apps.Read`) returns the apps the signed-in user can open in an
  environment, with `displayName`, `appType`, owner, icon and `appOpenUri`. The harness calls
  it once per environment and keeps the code apps.
* Chrome/Edge's **Local Network Access** checks (since Dec 2025) block a public origin
  (`apps.powerapps.com`) from calling `localhost` unless permission is granted.

### Model-driven apps
* Opened with `https://{org}.crm.dynamics.com/main.aspx?appname={UniqueName}` (or `appid=`).
  Embedding an MDA in an `<iframe>` is **unsupported**, so the harness must give the app a
  top-level browser surface, not a frame.
* The **Global Discovery Service** (`https://globaldisco.crm.dynamics.com/api/discovery/v2.0/Instances`)
  returns exactly the Dataverse environments the signed-in user can reach (it already hides
  disabled users, security-group-filtered users, and delegated-admin access). It is what
  make.powerapps.com uses for its own environment switcher. Separate endpoints exist for
  GCC, GCC High, DoD and China.
* Per environment, `GET {url}/api/data/v9.2/appmodules?$filter=uniquename eq '…'` tells us
  whether *the* app is installed there.

### Microsoft security building blocks
* **MSAL.NET + WAM broker** (`Microsoft.Identity.Client.Broker`): tokens come from the
  Windows Web Account Manager, which uses the device's Primary Refresh Token, honours
  Conditional Access (compliant device, MFA, token protection) and gives silent SSO with
  the Windows work account. Microsoft's recommended auth path for Windows desktop apps.
* **WebView2 with `AllowSingleSignOnUsingOSPrimaryAccount`**: the embedded Edge engine
  signs in to Entra with the OS account, so device-based Conditional Access policies pass
  (Electron/Chromium cannot do this) and users don't sign in a second time.

## 2. Technology decision

**.NET 10 WPF + Microsoft Edge WebView2**, UI rendered as HTML/CSS inside WebView2.

* Why not Electron: no OS-account SSO, fails device-compliance CA policies, ~150 MB of
  Chromium per app, and the enterprise is already on Edge/WebView2 (an evergreen runtime
  on every Windows 11 machine).
* Why WPF host + HTML UI: WPF gives a real Windows 11 window (snap layouts, DWM rounded
  corners, dark title bar). HTML gives the modern UI (rounded cards, motion, theming)
  without a third-party UI toolkit. No front-end build step, so it's simple to maintain.

## 3. Solution layout

```
PowerPlatformHarness.slnx
src/
  Harness.Shell/          shared library
    ShellWindow           chromeless Win11 window: custom title bar, 2 WebViews (UI + app)
    WebViewHost           one CoreWebView2Environment: OS SSO, local-network flags, profile dir
    UiBridge              typed JSON-RPC between C# and the HTML UI (UI view only)
    JobObject             kills child processes (npm, vite, pa) if the harness dies
    Identity/             AuthService (MSAL + WAM, DPAPI cache, remembered account),
                          CloudEndpoints, GlobalDiscovery
    wwwroot/shared        design system (shell.css), bridge.js, account.js (sign-in screen, account menu)
  Harness.CodeApps/       code app catalog + local development
    appsettings.json      Entra client id, cloud, app types, environment filters
    PublishedApps         GDS environments + Power Platform API apps per environment (and a demo source)
    AppCatalog            sign-in, parallel listing, cached list, pinned, recent
    CodeAppProject        reads power.config.json / package.json
    DevSession            npm install → npm run dev → Local Play URL (→ pa app run fallback)
    wwwroot               sign-in, apps gallery, projects home, launch progress, live logs
  Harness.ModelDriven/    ProCntrl SL host
    appsettings.json      app unique name, Entra client id, cloud, filters, env labels/colours
    Environments          GDS source + per-environment app checks (and a demo source)
    EnvironmentCatalog    filter, parallel checks, cached list (instant start), pinned, last used
    MdaWindowController   one window: picker ↔ app, title-bar environment badge, Alt+E
    wwwroot               environment picker, demo MDA page
docs/                     ARCHITECTURE.md, APP-REGISTRATION.md
scripts/
  New-HarnessAppRegistration.ps1   creates the shared Entra public client (Microsoft Graph PowerShell)
  New-HarnessIcons.ps1             regenerates the two .ico files
```

## 4. Runtime flows

### Sign-in (both harnesses)
1. Start-up shows the **Sign in with Microsoft** screen. If an account signed in before, the
   button reads **Continue as <name>**; "Use a different account" opens the WAM account picker.
   With `auth.autoSignIn: true` the screen is skipped when that account signs in silently.
2. The button tries a silent token (remembered account, then the Windows account) and falls back
   to the interactive WAM prompt (new user, MFA, Conditional Access step-up).
3. The cached list is shown at once only if the same user signs in again, then refreshed.
4. **Sign out** clears MSAL accounts, the remembered account, the cached list and WebView cookies.

### Code Apps: published apps
1. GDS → environments the user is a member of → `includeEnvironments`/`excludeEnvironments`,
   plus `extraEnvironmentIds` (environments without Dataverse).
2. One Power Platform API token (so consent is asked once), then "Get Apps" for every
   environment in parallel (6 at a time), following `nextLink`. Apps appear as each environment
   answers. 401/403 marks the environment as "couldn't be searched"; 404 means no apps.
3. Keep apps whose `appType` is in `catalog.appTypes` (default `CodeApp`).
4. Clicking an app opens its `appOpenUri` (or `/play/e/{env}/a/{app}`) with `hidenavbar=true`
   in the app WebView; the title bar shows the environment badge and **All apps**.

### Code Apps: local development
1. Home screen lists recent projects (or **Open folder…**). It reads `power.config.json`
   for the app name, environment id and region.
2. **Launch**: `npm install` if `node_modules` is missing, then `npm run dev`. Output is
   streamed, ANSI-stripped and parsed for `Local:` (dev server) and `Local Play:` URLs.
3. If the project has no Vite plugin, the harness starts `pa app run` (or legacy
   `pac code run`) and reads its Local Play URL. If neither is available, it builds the
   URL from `power.config.json`.
4. The play URL opens in the app WebView of a chromeless window, so the app looks like a
   desktop program. HMR works as in a browser. Title bar: app name, environment pill,
   live status dot, reload, logs, open in browser, DevTools, stop.
5. All child processes live in a Job Object, so closing the window (or a crash) kills them.

### ProCntrl SL
1. Sign in (above). The cached environment list shows right away for a returning user.
2. GDS → environments the user can access → apply configured filters (org type,
   include/exclude lists).
3. In parallel (6 at a time), for each environment: silent token, then check the app is
   installed. Cards update live: **Ready**, **App not installed**, **No access**,
   **Sign-in required**, **Error**.
4. The user picks an environment (click, Enter, or Ctrl+Enter for a new window). The app
   WebView opens `main.aspx?appname=…` and WebView2 SSO signs in with no prompt.
5. Title bar: environment pill in the environment's colour (production-safe visual cue),
   click it to switch. Popups that stay inside Microsoft hosts open in harness windows with
   `window.opener` kept; other links go to the default browser.

## 5. Security posture
* No secrets anywhere: public client, delegated permissions only (Dataverse
  `user_impersonation`, Power Platform API `PowerApps.Apps.Read`). Everything the user sees
  comes from their own access.
* Tokens: WAM holds refresh tokens (device-bound). MSAL's cache is DPAPI-encrypted per user.
* The HTML bridge is only attached to the harness's own `https://harness.local` origin;
  pages loaded from Power Platform cannot call into the host.
* The app WebView runs the stock Edge security model; the harness only adds navigation
  policy (external links leave the app).
* DevTools in ProCntrl SL are off by default (config switch).

## 6. Verifying without a tenant
`ProCntrl SL.exe --demo` (24 synthetic environments, mock app page) and
`Harness.CodeApps.exe --demo` (7 environments, 14 sample code apps, one environment without
access) run the sign-in and listing flow offline with a fake user. Local development can be
checked against any code app project; the Local Play step needs a real environment.

Not yet checked against a real tenant: the exact `appType` value code apps report in
"Get Apps" (assumed `CodeApp`; set `catalog.appTypes` to `[]` to see what comes back) and the
sovereign-cloud Power Platform API hosts (overridable with `catalog.powerPlatformApi`).

## 7. Future work
* Check the user's security roles against `appmoduleroles_association` (needs business-unit
  role mapping) to also hide "installed but not assigned" environments.
* MSIX packaging + Intune deployment, auto-update.
* Per-environment WebView profiles if users ever need several tenants at once.
