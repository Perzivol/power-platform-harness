<#
.SYNOPSIS
  Creates the Entra ID app registration used by both harnesses (Code Apps and Model-Driven).

.DESCRIPTION
  Creates (or updates) a single-tenant public client with:
    - redirect URIs for the Windows broker (WAM) and the browser fallback
    - "Allow public client flows" turned on
    - Dataverse (Dynamics CRM) › user_impersonation, delegated
        used by both harnesses to find the environments the user can reach (Global Discovery)
        and, in the Model-Driven Harness, to check the app in each environment
    - Power Platform API › PowerApps.Apps.Read, delegated
        used by the Code Apps Harness to list the apps the user can open in each environment
  Optionally grants tenant-wide admin consent, then prints the "auth" block for appsettings.json.

  Needs the Microsoft.Graph PowerShell module:
    Install-Module Microsoft.Graph.Applications, Microsoft.Graph.Identity.SignIns -Scope CurrentUser

.PARAMETER TenantId
  Tenant id or primary domain (contoso.onmicrosoft.com).

.PARAMETER DisplayName
  Name of the app registration.

.PARAMETER GrantAdminConsent
  Grant admin consent for both permissions for all users (needs a Cloud Application
  Administrator, Application Administrator or Privileged Role Administrator account).

.PARAMETER SkipPowerPlatformApi
  Don't add PowerApps.Apps.Read (only the Model-Driven Harness will use this registration).

.PARAMETER Environment
  Graph cloud: Global (default), USGov, USGovDoD, China.

.EXAMPLE
  ./New-HarnessAppRegistration.ps1 -TenantId contoso.onmicrosoft.com -GrantAdminConsent
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [string] $TenantId,
    [string] $DisplayName = "Power Platform Harness",
    [switch] $GrantAdminConsent,
    [switch] $SkipPowerPlatformApi,
    [ValidateSet("Global", "USGov", "USGovDoD", "China")] [string] $Environment = "Global"
)

$ErrorActionPreference = "Stop"

# First-party APIs. Scope ids are looked up on each service principal, never hard-coded.
$DataverseAppId     = "00000007-0000-0000-c000-000000000000"   # Dataverse / Dynamics CRM
$PowerPlatformAppId = "8578e004-a5c6-46e7-913e-12f58912df43"   # Power Platform API

foreach ($module in "Microsoft.Graph.Applications", "Microsoft.Graph.Identity.SignIns") {
    if (-not (Get-Module -ListAvailable -Name $module)) {
        throw "Module $module is not installed. Run: Install-Module $module -Scope CurrentUser"
    }
}

$scopes = @("Application.ReadWrite.All")
if ($GrantAdminConsent) { $scopes += "DelegatedPermissionGrant.ReadWrite.All" }
Connect-MgGraph -TenantId $TenantId -Scopes $scopes -Environment $Environment -NoWelcome | Out-Null

function Get-ApiScope {
    param([string] $AppId, [string] $Scope, [string] $Name, [switch] $CreateIfMissing)
    $sp = Get-MgServicePrincipal -Filter "appId eq '$AppId'" | Select-Object -First 1
    if (-not $sp -and $CreateIfMissing -and $PSCmdlet.ShouldProcess($Name, "Create service principal for first-party API")) {
        # The Power Platform API service principal isn't always present in a tenant yet.
        $sp = New-MgServicePrincipal -AppId $AppId
    }
    if (-not $sp) { throw "$Name service principal not found in this tenant. Is Power Platform provisioned?" }
    $permission = $sp.Oauth2PermissionScopes | Where-Object Value -eq $Scope | Select-Object -First 1
    if (-not $permission) { throw "$Scope scope not found on the $Name service principal." }
    [pscustomobject]@{ AppId = $AppId; Sp = $sp; Scope = $Scope; ScopeId = $permission.Id; Name = $Name }
}

$apis = @(Get-ApiScope -AppId $DataverseAppId -Scope "user_impersonation" -Name "Dataverse")
if (-not $SkipPowerPlatformApi) {
    $apis += Get-ApiScope -AppId $PowerPlatformAppId -Scope "PowerApps.Apps.Read" -Name "Power Platform API" -CreateIfMissing
}

$required = @($apis | ForEach-Object {
    @{ ResourceAppId = $_.AppId; ResourceAccess = @(@{ Id = $_.ScopeId; Type = "Scope" }) }
})

$existing = Get-MgApplication -Filter "displayName eq '$DisplayName'" | Select-Object -First 1
if ($existing) {
    Write-Warning "An app registration named '$DisplayName' already exists ($($existing.AppId)). Updating it."
    $app = $existing
    # Merge: keep permissions that are already there, add ours.
    $merged = @($existing.RequiredResourceAccess | Where-Object { $_.ResourceAppId -notin $apis.AppId } | ForEach-Object {
        @{ ResourceAppId = $_.ResourceAppId; ResourceAccess = @($_.ResourceAccess | ForEach-Object { @{ Id = $_.Id; Type = $_.Type } }) }
    })
    foreach ($api in $apis) {
        $current = $existing.RequiredResourceAccess | Where-Object ResourceAppId -eq $api.AppId | Select-Object -First 1
        $access = @($current.ResourceAccess | ForEach-Object { @{ Id = $_.Id; Type = $_.Type } })
        if (-not ($access | Where-Object { $_.Id -eq $api.ScopeId })) { $access += @{ Id = $api.ScopeId; Type = "Scope" } }
        $merged += @{ ResourceAppId = $api.AppId; ResourceAccess = $access }
    }
    if ($PSCmdlet.ShouldProcess($app.AppId, "Update API permissions")) {
        Update-MgApplication -ApplicationId $app.Id -RequiredResourceAccess $merged
    }
}
elseif ($PSCmdlet.ShouldProcess($DisplayName, "Create app registration")) {
    $app = New-MgApplication -DisplayName $DisplayName -SignInAudience "AzureADMyOrg" `
        -IsFallbackPublicClient:$true -RequiredResourceAccess $required
}
else { return }

# Redirect URIs need the client id, so set them after creation.
$redirects = @(
    "ms-appx-web://microsoft.aad.brokerplugin/$($app.AppId)",
    "http://localhost"
)
if ($PSCmdlet.ShouldProcess($app.AppId, "Set public client redirect URIs")) {
    Update-MgApplication -ApplicationId $app.Id -IsFallbackPublicClient:$true `
        -PublicClient @{ RedirectUris = $redirects }
}

# A service principal is needed in the tenant for consent and Conditional Access targeting.
$sp = Get-MgServicePrincipal -Filter "appId eq '$($app.AppId)'" | Select-Object -First 1
if (-not $sp -and $PSCmdlet.ShouldProcess($app.AppId, "Create service principal")) {
    $sp = New-MgServicePrincipal -AppId $app.AppId
}

if ($GrantAdminConsent -and $sp) {
    foreach ($api in $apis) {
        $grant = Get-MgOauth2PermissionGrant -Filter "clientId eq '$($sp.Id)' and resourceId eq '$($api.Sp.Id)' and consentType eq 'AllPrincipals'" |
            Select-Object -First 1
        if ($grant) {
            if ($grant.Scope -notmatch "(^|\s)$([regex]::Escape($api.Scope))(\s|$)" -and
                $PSCmdlet.ShouldProcess("$($api.Name) $($api.Scope)", "Add to existing grant")) {
                Update-MgOauth2PermissionGrant -OAuth2PermissionGrantId $grant.Id -Scope "$($grant.Scope) $($api.Scope)".Trim()
            }
        }
        elseif ($PSCmdlet.ShouldProcess("All users", "Grant admin consent for $($api.Name) $($api.Scope)")) {
            New-MgOauth2PermissionGrant -ClientId $sp.Id -ResourceId $api.Sp.Id `
                -ConsentType "AllPrincipals" -Scope $api.Scope | Out-Null
        }
    }
}

$tenant = (Get-MgContext).TenantId

Write-Host ""
Write-Host "App registration ready." -ForegroundColor Green
Write-Host "  Name        : $DisplayName"
Write-Host "  Client id   : $($app.AppId)"
Write-Host "  Tenant id   : $tenant"
Write-Host "  Redirects   : $($redirects -join ', ')"
Write-Host "  Permissions : $(($apis | ForEach-Object { "$($_.Name) › $($_.Scope)" }) -join ', ')"
Write-Host "  Consent     : $(if ($GrantAdminConsent) { 'granted for all users' } else { 'not granted (users will be prompted, or grant it in the Entra admin center)' })"
Write-Host ""
Write-Host "Paste into appsettings.json next to Harness.CodeApps.exe and ProCntrl SL.exe:" -ForegroundColor Cyan
@"
"auth": {
  "clientId": "$($app.AppId)",
  "tenantId": "$tenant",
  "useBroker": true,
  "autoSignIn": false
}
"@ | Write-Host
