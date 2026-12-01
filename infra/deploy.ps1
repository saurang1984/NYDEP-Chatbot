<#
.SYNOPSIS
  Provisions Azure resources (Bicep) and deploys the NYC DEP AI Assistant API and Web to Azure Container Apps.

.DESCRIPTION
  Phase 1: Bicep with the currently running images (or none on first run) -> foundation (registry, identities,
           environment, Foundry, Search, monitoring).
  Build:   dotnet SDK container publishing (no Docker required) -> push linux-x64 images to Azure Container Registry
           using an Entra ID token.
  Phase 2: Bicep with the new image tags -> container apps, availability tests and alerts.

.EXAMPLE
  ./infra/deploy.ps1 -ResourceGroup sp-nyc-dep-chatbot -SubscriptionId <sub-id>

.EXAMPLE
  # Code-only redeploy (build, push, roll the container apps to the new images)
  ./infra/deploy.ps1 -ResourceGroup sp-nyc-dep-chatbot -SubscriptionId <sub-id> -SkipInfrastructure
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ResourceGroup,
    [Parameter(Mandatory)] [string] $SubscriptionId,
    [string] $Location = 'centralus',
    [string] $ParametersFile = (Join-Path $PSScriptRoot 'parameters/main.bicepparam'),
    [string] $DeploymentName = 'nycdep-main',
    [switch] $SkipInfrastructure,
    [switch] $SkipApps
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$template = Join-Path $PSScriptRoot 'main.bicep'

function Invoke-Az {
    param([Parameter(ValueFromRemainingArguments)] [string[]] $Arguments)
    # az writes warnings to stderr; judge success by exit code, not by stderr output.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $output = & az @Arguments 2>&1 } finally { $ErrorActionPreference = $previous }
    $stderr = @($output | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] })
    if ($LASTEXITCODE -ne 0) { throw "az $($Arguments -join ' ') failed (exit $LASTEXITCODE): $($stderr -join [Environment]::NewLine)" }
    $stderr | ForEach-Object { Write-Verbose $_ }
    return $output | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] }
}

function Get-RunningImage([string] $AppName) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $image = & az containerapp show -g $ResourceGroup -n $AppName --query "properties.template.containers[0].image" -o tsv 2>$null } finally { $ErrorActionPreference = $previous }
    if ($LASTEXITCODE -eq 0) { return "$image".Trim() } else { return '' }
}

function Invoke-Bicep([string] $ApiImage, [string] $WebImage) {
    Invoke-Az deployment group create --name $DeploymentName --resource-group $ResourceGroup `
        --template-file $template --parameters $ParametersFile `
        --parameters "apiImage=$ApiImage" "webImage=$WebImage" --output none | Out-Null
}

function Get-Outputs {
    Invoke-Az deployment group show --name $DeploymentName --resource-group $ResourceGroup --query properties.outputs --output json | ConvertFrom-Json
}

Invoke-Az account set --subscription $SubscriptionId | Out-Null

if (-not $SkipInfrastructure) {
    Write-Host "==> Ensuring resource group $ResourceGroup ($Location)" -ForegroundColor Cyan
    Invoke-Az group create --name $ResourceGroup --location $Location --output none | Out-Null
}

$outputs = $null
try { $outputs = Get-Outputs } catch { $outputs = $null }
$apiAppName = if ($outputs) { $outputs.apiAppName.value } else { '' }
$webAppName = if ($outputs) { $outputs.webAppName.value } else { '' }
$currentApi = if ($apiAppName) { Get-RunningImage $apiAppName } else { '' }
$currentWeb = if ($webAppName) { Get-RunningImage $webAppName } else { '' }

if (-not $SkipInfrastructure -or -not $outputs -or -not $outputs.registryLoginServer) {
    Write-Host "==> Phase 1: infrastructure (Bicep)" -ForegroundColor Cyan
    Invoke-Bicep $currentApi $currentWeb
    $outputs = Get-Outputs
    $apiAppName = $outputs.apiAppName.value
    $webAppName = $outputs.webAppName.value
}

$apiImage = $currentApi
$webImage = $currentWeb

if (-not $SkipApps) {
    $registry = $outputs.registryName.value
    $loginServer = $outputs.registryLoginServer.value
    $tag = (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')

    Write-Host "==> Authenticating to $loginServer (Entra ID token)" -ForegroundColor Cyan
    $token = Invoke-Az acr login --name $registry --expose-token --query accessToken --output tsv
    $env:DOTNET_CONTAINER_REGISTRY_UNAME = '00000000-0000-0000-0000-000000000000'
    $env:DOTNET_CONTAINER_REGISTRY_PWORD = "$token".Trim()
    try {
        foreach ($app in @(
            @{ Project = 'src/NYCDEPChatbot.Api/NYCDEPChatbot.Api.csproj'; Repository = 'nycdep-api' },
            @{ Project = 'src/NYCDEPChatbot.Web/NYCDEPChatbot.Web.csproj'; Repository = 'nycdep-web' })) {
            Write-Host "==> Building and pushing $($app.Repository):$tag" -ForegroundColor Cyan
            dotnet publish (Join-Path $root $app.Project) -c Release --os linux --arch x64 -t:PublishContainer `
                -p:ContainerRegistry=$loginServer -p:ContainerRepository=$($app.Repository) -p:ContainerImageTags=$tag --nologo -v quiet
            if ($LASTEXITCODE -ne 0) { throw "Container publish failed for $($app.Project)" }
        }
    }
    finally {
        Remove-Item Env:DOTNET_CONTAINER_REGISTRY_UNAME, Env:DOTNET_CONTAINER_REGISTRY_PWORD -ErrorAction SilentlyContinue
    }

    $apiImage = "$loginServer/nycdep-api:$tag"
    $webImage = "$loginServer/nycdep-web:$tag"
}

if ($apiImage -and $webImage) {
    $appsExist = [bool](Get-RunningImage $apiAppName) -and [bool](Get-RunningImage $webAppName)
    if ($SkipInfrastructure -and $appsExist) {
        Write-Host "==> Rolling container apps to $apiImage / $webImage" -ForegroundColor Cyan
        Invoke-Az containerapp update -g $ResourceGroup -n $apiAppName --image $apiImage --output none | Out-Null
        Invoke-Az containerapp update -g $ResourceGroup -n $webAppName --image $webImage --output none | Out-Null
    }
    else {
        Write-Host "==> Phase 2: container apps + monitoring (Bicep)" -ForegroundColor Cyan
        Invoke-Bicep $apiImage $webImage
    }
    $outputs = Get-Outputs
}

Write-Host ""
Write-Host "Web app : $($outputs.webUrl.value)" -ForegroundColor Green
Write-Host "API     : $($outputs.apiUrl.value)/api/health" -ForegroundColor Green
Write-Host "Foundry : $($outputs.foundryProjectEndpoint.value)" -ForegroundColor Green
Write-Host "Search  : $($outputs.searchEndpoint.value) (index: $($outputs.searchIndexName.value))" -ForegroundColor Green
