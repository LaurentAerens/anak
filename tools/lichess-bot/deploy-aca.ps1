<#
.SYNOPSIS
    Builds and deploys zanak-bot and anak-bot to Azure Container Apps (Workload Profiles / Consumption mode)
    using `bicep deploy` in Deployment Stack mode (`aca.bicepparam` + `bicepconfig.json`).

.EXAMPLE
    .\tools\lichess-bot\deploy-aca.ps1 `
        -ResourceGroup "rg-bicepbrainbite-10-6" `
        -AcrName "zanakbotacrla01"
#>
[CmdletBinding()]
param(
    [ValidateSet("zanak", "anak", "all")]
    [string]$Engine = "all",
    [string]$Subscription = "",
    [string]$ResourceGroup = "rg-bicepbrainbite-10-6",
    [string]$Location = "westeurope",
    [string]$AcrName = "zanakbotacrla01",
    [switch]$RemoteBuild,
    [switch]$SkipBuild,
    [string]$ZanakToken = "",
    [string]$AnakToken = ""
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$BicepparamFile = Join-Path $PSScriptRoot "aca.bicepparam"

# Load .env tokens as fallback if not passed via parameters or environment variables
$DotEnvPath = Join-Path $RepoRoot ".env"
$DotEnv = @{}
if (Test-Path $DotEnvPath) {
    Get-Content $DotEnvPath | ForEach-Object {
        if ($_ -match '^([^#=]+)=(.*)$') {
            $DotEnv[$matches[1].Trim()] = $matches[2].Trim().Trim('"').Trim("'")
        }
    }
}

$ResolvedZanakToken = if (-not [string]::IsNullOrWhiteSpace($ZanakToken)) { $ZanakToken }
    elseif (-not [string]::IsNullOrWhiteSpace($env:ZANAK_LICHESS_TOKEN)) { $env:ZANAK_LICHESS_TOKEN }
    else { $DotEnv["ZANAK_LICHESS_TOKEN"] }

$ResolvedAnakToken = if (-not [string]::IsNullOrWhiteSpace($AnakToken)) { $AnakToken }
    elseif (-not [string]::IsNullOrWhiteSpace($env:ANAK_LICHESS_TOKEN)) { $env:ANAK_LICHESS_TOKEN }
    else { $DotEnv["ANAK_LICHESS_TOKEN"] }

if ([string]::IsNullOrWhiteSpace($ResolvedZanakToken) -or [string]::IsNullOrWhiteSpace($ResolvedAnakToken)) {
    throw "Missing ZANAK_LICHESS_TOKEN or ANAK_LICHESS_TOKEN. Set them in .env or environment variables, or pass -ZanakToken and -AnakToken."
}

$SubArgs = @()
if (-not [string]::IsNullOrWhiteSpace($Subscription)) {
    $SubArgs = @("--subscription", $Subscription)
}

Write-Host "Repo root: $RepoRoot"

Write-Host "1/4 Ensuring resource group '$ResourceGroup' exists in '$Location'..."
az group create @SubArgs --name $ResourceGroup --location $Location --only-show-errors --output none

Write-Host "2/4 Ensuring Azure Container Registry '$AcrName' exists..."
az acr create @SubArgs --resource-group $ResourceGroup --name $AcrName --sku Basic --admin-enabled true --only-show-errors --output none

$AcrServer = az acr show @SubArgs --name $AcrName --query loginServer -o tsv --only-show-errors
$EnginesToBuild = if ($Engine -eq "all") { @("zanak", "anak") } else { @($Engine) }

foreach ($eng in $EnginesToBuild) {
    $imageTag = "${eng}-lichess-bot:latest"

    if ($SkipBuild) {
        Write-Host "3/4 Skipping image build (-SkipBuild); reusing '$AcrServer/$imageTag'..."
    }
    elseif ($RemoteBuild) {
        Write-Host "3/4 Building container image '$imageTag' (engine=$eng) in ACR (-RemoteBuild)..."
        az acr build @SubArgs `
            --registry $AcrName `
            --image $imageTag `
            --build-arg "ENGINE=$eng" `
            --file (Join-Path $RepoRoot "tools\lichess-bot\Dockerfile") `
            --only-show-errors `
            $RepoRoot
    }
    else {
        $AcrUser = az acr credential show @SubArgs --name $AcrName --query username -o tsv --only-show-errors
        $AcrPassword = az acr credential show @SubArgs --name $AcrName --query "passwords[0].value" -o tsv --only-show-errors

        Write-Host "3/4 Building and pushing '$AcrServer/$imageTag' (engine=$eng) locally via Docker..."
        docker build -f (Join-Path $RepoRoot "tools\lichess-bot\Dockerfile") --build-arg ENGINE=$eng -t "$AcrServer/$imageTag" $RepoRoot
        if ($LASTEXITCODE -ne 0) { throw "docker build failed." }

        $AcrPassword | docker login $AcrServer --username $AcrUser --password-stdin
        if ($LASTEXITCODE -ne 0) { throw "docker login failed." }

        docker push "$AcrServer/$imageTag"
        if ($LASTEXITCODE -ne 0) { throw "docker push failed." }
    }
}

$env:ZANAK_LICHESS_TOKEN = $ResolvedZanakToken
$env:ANAK_LICHESS_TOKEN = $ResolvedAnakToken

Write-Host "4/4 Deploying stack via 'bicep deploy $BicepparamFile'..."
bicep deploy $BicepparamFile
if ($LASTEXITCODE -ne 0) { throw "bicep deploy failed." }

$SubId = az account show @SubArgs --query id -o tsv --only-show-errors
foreach ($eng in $EnginesToBuild) {
    $appName = "$eng-lichess-bot"
    $rev = az resource show --ids "/subscriptions/$SubId/resourceGroups/$ResourceGroup/providers/Microsoft.App/containerApps/$appName" --query "properties.latestRevisionName" -o tsv --only-show-errors
    if (-not [string]::IsNullOrWhiteSpace($rev)) {
        Write-Host "Restarting '$appName' revision '$rev' to pull latest image..."
        az rest --method post --uri "https://management.azure.com/subscriptions/$SubId/resourceGroups/$ResourceGroup/providers/Microsoft.App/containerApps/$appName/revisions/$rev/restart?api-version=2024-03-01" --only-show-errors --output none
    }
}

Write-Host ""
Write-Host "Deployment stack complete!"
