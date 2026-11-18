param(
    [string]$WorkspaceId = "bd8e2524-c399-4dde-81fa-89e172b0bffc",

    [Parameter(Mandatory = $true)]
    [string]$RequestName,

    [string]$BearerToken,

    [string]$PostmanApiKey = $env:POSTMAN_API_KEY,
    [string]$EnvironmentName = "Membership",
    [string]$CadwFallbackValue = "https://api-cadw-ticketing-uat.ecr-aws.co.uk",
    [string]$FallbackStatePath = (Join-Path $env:LOCALAPPDATA 'AiKit\postman\name_queue_index.state'),

    [int]$Limit = 25,

    [string]$OutputJsonPath
)

$ErrorActionPreference = 'Stop'

$requestAliases = @{
    "autorenewal" = "CreateDebitTransaction"
}

$resolvedRequestName = $RequestName
$aliasKey = $RequestName.ToLowerInvariant()
if ($requestAliases.ContainsKey($aliasKey)) {
    $resolvedRequestName = $requestAliases[$aliasKey]
    Write-Host "Alias mapped: $RequestName -> $resolvedRequestName"
}

function Invoke-PostmanSearch {
    param(
        [string]$WsId,
        [string]$Name,
        [int]$PageLimit
    )

    $raw = & postman search requests $Name --filter "workspaceId=$WsId" -n $PageLimit -o json
    if (-not $raw) {
        throw "No output from postman search."
    }

    try {
        return $raw | ConvertFrom-Json
    }
    catch {
        throw "Failed to parse search JSON output: $($_.Exception.Message)"
    }
}

function Get-PostmanEnvironmentWithCadw {
    param(
        [string]$WsId,
        [string]$ApiKey
    )

    if (-not $ApiKey) {
        Write-Host "POSTMAN_API_KEY is not set. Skip auto environment resolve for cadw."
        return $null
    }

    $headers = @{
        "X-Api-Key" = $ApiKey
    }

    try {
        $envList = Invoke-RestMethod -Method Get -Uri "https://api.postman.com/environments?workspace=$WsId" -Headers $headers
    }
    catch {
        Write-Host "Failed to list environments from Postman API: $($_.Exception.Message)"
        return $null
    }

    if (-not $envList.environments) {
        return $null
    }

    foreach ($envItem in $envList.environments) {
        $envRef = if ($envItem.uid) { $envItem.uid } else { $envItem.id }
        if (-not $envRef) {
            continue
        }

        try {
            $detail = Invoke-RestMethod -Method Get -Uri "https://api.postman.com/environments/$envRef" -Headers $headers
        }
        catch {
            continue
        }

        if (-not $detail.environment -or -not $detail.environment.values) {
            continue
        }

        $cadwVar = $detail.environment.values | Where-Object {
            $_.key -eq "cadw" -and $_.enabled -ne $false -and -not [string]::IsNullOrWhiteSpace($_.value)
        } | Select-Object -First 1

        $envNameMatched = $false
        if ($detail.environment.name -and $EnvironmentName) {
            $envNameMatched = $detail.environment.name.Trim().ToLowerInvariant() -eq $EnvironmentName.Trim().ToLowerInvariant()
        }

        if ($cadwVar -and $envNameMatched) {
            return [pscustomobject]@{
                id = $envRef
                name = $detail.environment.name
                cadw = $cadwVar.value
                values = $detail.environment.values
            }
        }
    }

    return $null
}

function Set-PostmanEnvironmentValue {
    param(
        [string]$EnvironmentId,
        [string]$ApiKey,
        [string]$Key,
        [string]$Value,
        [object[]]$ExistingValues
    )

    if (-not $ApiKey -or -not $EnvironmentId -or -not $Key) {
        return $false
    }

    $headers = @{
        "X-Api-Key" = $ApiKey
        "Content-Type" = "application/json"
    }

    try {
        $detail = Invoke-RestMethod -Method Get -Uri "https://api.postman.com/environments/$EnvironmentId" -Headers @{ "X-Api-Key" = $ApiKey }
    }
    catch {
        Write-Host "Failed to fetch environment detail for update: $($_.Exception.Message)"
        return $false
    }

    if (-not $detail.environment) {
        Write-Host "Environment detail is empty; skip update '$Key'."
        return $false
    }

    $values = @()
    if ($ExistingValues) {
        $values = @($ExistingValues)
    }
    elseif ($detail.environment.values) {
        $values = @($detail.environment.values)
    }

    $found = $false
    for ($i = 0; $i -lt $values.Count; $i++) {
        if ($values[$i].key -eq $Key) {
            $values[$i].value = $Value
            if ($null -eq $values[$i].enabled) { $values[$i].enabled = $true }
            $found = $true
            break
        }
    }

    if (-not $found) {
        $values += [pscustomobject]@{
            key = $Key
            value = $Value
            type = "default"
            enabled = $true
        }
    }

    $payload = @{
        environment = @{
            name = $detail.environment.name
            values = $values
        }
    } | ConvertTo-Json -Depth 20

    try {
        Invoke-RestMethod -Method Put -Uri "https://api.postman.com/environments/$EnvironmentId" -Headers $headers -Body $payload | Out-Null
        return $true
    }
    catch {
        Write-Host "Failed to update environment variable '$Key': $($_.Exception.Message)"
        return $false
    }
}

function Get-FallbackQueueIndex {
    param(
        [string]$StatePath
    )

    if (-not $StatePath) {
        return 0
    }

    if (-not (Test-Path -LiteralPath $StatePath)) {
        return 0
    }

    try {
        $raw = Get-Content -LiteralPath $StatePath -Raw
        if ($raw -and $raw.Trim() -match '^\d+$') {
            return [int]$raw.Trim()
        }
    }
    catch {
        Write-Host "Failed to read fallback queue index state: $($_.Exception.Message)"
    }

    return 0
}

function Set-FallbackQueueIndex {
    param(
        [string]$StatePath,
        [int]$Value
    )

    if (-not $StatePath) {
        return
    }

    try {
        $dir = Split-Path -Parent $StatePath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Path $dir -Force | Out-Null
        }

        Set-Content -LiteralPath $StatePath -Value "$Value" -Encoding ascii
    }
    catch {
        Write-Host "Failed to persist fallback queue index state: $($_.Exception.Message)"
    }
}

$searchResult = Invoke-PostmanSearch -WsId $WorkspaceId -Name $resolvedRequestName -PageLimit $Limit

if (-not $searchResult.data -or $searchResult.data.Count -eq 0) {
    throw "No request found with name contains '$resolvedRequestName' in workspace '$WorkspaceId'."
}

$selected = $searchResult.data | Where-Object { $_.name -eq $resolvedRequestName } | Select-Object -First 1
if (-not $selected) {
    $selected = $searchResult.data | Select-Object -First 1
}

if (-not $selected.collection -or -not $selected.collection.id) {
    throw "Found request '$($selected.name)' but missing collection id."
}

$collectionId = $selected.collection.id
$itemName = $selected.name

Write-Host "Running request: $($selected.name)"
Write-Host "CollectionId: $collectionId"
Write-Host "Item: $itemName"

if ($BearerToken) {
    Write-Host "Note: -BearerToken is ignored in collection run mode. Request auth/body are taken from saved Postman request."
}

$resolvedEnv = Get-PostmanEnvironmentWithCadw -WsId $WorkspaceId -ApiKey $PostmanApiKey

$runArgs = @("collection", "run", $collectionId, "-i", $itemName, "--verbose")
if ($resolvedEnv) {
    Write-Host "Using environment: $($resolvedEnv.name) [$($resolvedEnv.id)] with cadw=$($resolvedEnv.cadw)"
    $runArgs += @("-e", $resolvedEnv.id)
}
else {
    $fallbackQueueIndex = Get-FallbackQueueIndex -StatePath $FallbackStatePath
    Write-Host "No matching saved environment found. Fallback to --env-var cadw=$CadwFallbackValue"
    Write-Host "Using fallback queue index: name_queue_index=$fallbackQueueIndex"
    $runArgs += @(
        "--env-var", "cadw=$CadwFallbackValue",
        "--env-var", "name_queue_index=$fallbackQueueIndex"
    )
}

$responseRaw = & postman @runArgs

if ($resolvedEnv -and $PostmanApiKey) {
    $currentIndexVar = $resolvedEnv.values | Where-Object { $_.key -eq "name_queue_index" } | Select-Object -First 1
    $currentIndex = 0
    if ($currentIndexVar -and $currentIndexVar.value -match '^\d+$') {
        $currentIndex = [int]$currentIndexVar.value
    }
    $nextIndex = $currentIndex + 1

    $updated = Set-PostmanEnvironmentValue `
        -EnvironmentId $resolvedEnv.id `
        -ApiKey $PostmanApiKey `
        -Key "name_queue_index" `
        -Value "$nextIndex" `
        -ExistingValues $resolvedEnv.values

    if ($updated) {
        Write-Host "Updated environment variable: name_queue_index $currentIndex -> $nextIndex"
    }
}
elseif (-not $resolvedEnv) {
    $nextFallbackQueueIndex = $fallbackQueueIndex + 1
    Set-FallbackQueueIndex -StatePath $FallbackStatePath -Value $nextFallbackQueueIndex
    Write-Host "Updated fallback queue index: name_queue_index $fallbackQueueIndex -> $nextFallbackQueueIndex"
}

if ($OutputJsonPath) {
    $responseRaw | Out-File -FilePath $OutputJsonPath -Encoding utf8
    Write-Host "Saved response output to: $OutputJsonPath"
}

$responseRaw
