# App registration

Both harnesses sign in with Microsoft Entra ID when the user clicks **Sign in with Microsoft**.
They then use that account's own permissions to decide what to show:

| Harness | Calls | Permission (delegated) |
|---|---|---|
| Both | **Global Discovery Service**: the Dataverse environments the user is a member of | Dataverse › `user_impersonation` |
| ProCntrl SL | **Dataverse Web API** in each environment: is ProCntrl SL there and can the user reach it | Dataverse › `user_impersonation` |
| Code Apps | **Power Platform API** ("Apps - Get Apps") in each environment: the apps the user can open | Power Platform API › `PowerApps.Apps.Read` |

That needs one **public client** app registration in your tenant, shared by both harnesses. An
Entra admin creates it once. Users never see a secret, because a desktop app has none.

> Every call runs **as the user** (delegated), so Power Platform security still decides what each
> person sees: environment membership and security roles for ProCntrl SL, app sharing for code
> apps. The registration gives no one access they don't already have. The apps themselves run
> inside WebView2 and sign in with the normal Power Apps web sign-in (SSO with the Windows account).

## Option A: script (recommended)

```powershell
# Needs the Microsoft.Graph PowerShell module and an account that can create app registrations.
./scripts/New-HarnessAppRegistration.ps1 -TenantId contoso.onmicrosoft.com -GrantAdminConsent
```

The script creates (or updates) the registration, adds the redirect URIs and both permissions,
creates the Power Platform API service principal in the tenant if it is missing, optionally
grants tenant-wide admin consent, and prints the `auth` block to paste into both
`appsettings.json` files. Add `-SkipPowerPlatformApi` if only ProCntrl SL will use it.

## Option B: Entra admin center

1. **Entra admin center → Applications → App registrations → New registration**
   - Name: `Power Platform Harness` (any name)
   - Supported account types: **Accounts in this organizational directory only**
   - Redirect URI: leave empty for now → **Register**
2. Copy the **Application (client) ID** and **Directory (tenant) ID** from *Overview*.
3. **Authentication → Add a platform → Mobile and desktop applications**, add both:
   - `ms-appx-web://microsoft.aad.brokerplugin/<client-id>` (Windows broker / WAM)
   - `http://localhost` (browser fallback when WAM is unavailable)
4. Still on *Authentication*: **Allow public client flows → Yes** → **Save**.
5. **API permissions → Add a permission → APIs my organization uses**:
   - **Dataverse** (also listed as *Dynamics CRM*, app id `00000007-0000-0000-c000-000000000000`)
     → **Delegated permissions → user_impersonation**.
   - **Power Platform API** (app id `8578e004-a5c6-46e7-913e-12f58912df43`)
     → **Delegated permissions → PowerApps → PowerApps.Apps.Read**.
     If it isn't listed, create its service principal first, then search again:
     `New-MgServicePrincipal -AppId 8578e004-a5c6-46e7-913e-12f58912df43`
6. **Grant admin consent for <tenant>** (otherwise each user is asked to consent on first
   sign-in, which many tenants block).

## Fill in appsettings.json

When you deploy with the setup programs, enter the client id and tenant on the installer's
**Microsoft sign-in** page, or pass `/CLIENTID=` and `/TENANTID=` for a silent install. Intune
and Group Policy can also set them as registry values; see [INSTALLERS.md](INSTALLERS.md).
Those values win over `appsettings.json`.

Otherwise, the same `auth` block goes next to `Harness.CodeApps.exe` and `ProCntrl SL.exe`:

```jsonc
"auth": {
  "clientId": "<application (client) id>",
  "tenantId": "<directory (tenant) id or contoso.onmicrosoft.com>",
  "useBroker": true,
  "autoSignIn": false
}
```

- `autoSignIn: false` (default): the sign-in screen always shows at start-up. If the user signed
  in before, the button reads **Continue as <name>** and signs in with one click.
- `autoSignIn: true`: skip the screen when the last account can sign in silently.

For ProCntrl SL also set the app:

```jsonc
"app": {
  "displayName": "ProCntrl SL",          // window title and sign-in screen
  "uniqueName": "<prefix>_procntrlsl",   // Power Apps → app → Properties → Unique name
  "appId": null,
  "accentColor": "#2563EB"
}
```

Sovereign clouds: set `discovery.cloud` (ProCntrl SL) or `catalog.cloud` (Code Apps) to `GCC`,
`USG` (GCC High), `DOD` or `China`. The harness picks the matching authority, discovery endpoint
and Power Platform API host. Register the app in that cloud's Entra and run the script with
`-Environment USGov`, `USGovDoD` or `China`.

## Narrowing the ProCntrl SL environment list (20–25 production instances)

The menu only shows environments the user is a member of, so most people see only their own.
To limit it further:

| Setting | Effect |
|---|---|
| `discovery.organizationTypes: [0]` | Production environments only (5 = sandbox) |
| `discovery.include: ["contosoemea", "contosoapac"]` | Allow-list by URL name, unique name, env id or host |
| `discovery.exclude: [...]` | Never show these |
| `discovery.verifyAppInstalled: true` | Check each environment for ProCntrl SL and the user's access; greys out the rest |
| `discovery.hideUnavailable: true` | Hide those environments instead of greying them out |
| `environments.<key>: { label, color, group }` | Friendly name, badge colour and group per environment |

## Conditional Access and security notes

- **WAM** (`useBroker: true`) gives device-bound tokens and passes device-compliance and
  hybrid-join Conditional Access policies. Leave it on unless you have a reason not to.
- Tokens are cached per Windows user, encrypted with **DPAPI**, under
  `%LOCALAPPDATA%\PowerPlatformHarness\CodeApps\` and `...\ModelDriven\`.
- WebView2 is started with OS single sign-on, so the app window reuses the Windows account's
  Primary Refresh Token instead of asking for a password.
- **Sign out** in the account menu clears the token cache, the remembered account, the cached
  list and the WebView's cookies.
- The harnesses request only the discovery scope, `https://<env>.crm.dynamics.com/user_impersonation`
  and `https://api.powerplatform.com/.default` (which carries `PowerApps.Apps.Read`). They never
  ask for Graph or admin permissions.

## Troubleshooting

| Symptom | Fix |
|---|---|
| Setup screen instead of the sign-in button | `auth.clientId` is still the placeholder |
| `AADSTS50011` redirect URI mismatch | Check the broker URI uses the exact client id, in lower case |
| `AADSTS65001` consent required | Grant admin consent (step 6) |
| `AADSTS650057` invalid resource | The Power Platform API permission is missing from the registration (step 5) |
| `AADSTS7000218` client assertion required | *Allow public client flows* is off (step 4) |
| Code Apps: "N environments couldn't be searched" | The user can't list apps there (no maker or user access), or the tenant blocks the Power Platform API |
| Code Apps: no apps although the user has some | Check `catalog.appTypes`; set it to `[]` to see every app type the API returns |
| ProCntrl SL: every environment shows **No access** | The user has no security role there, or the environment has a security group the user isn't in |
| ProCntrl SL: every environment shows **App missing** | `app.uniqueName` is wrong: copy it from the app's properties, including the publisher prefix |
