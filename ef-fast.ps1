<#
.SYNOPSIS
  Fast "dotnet ef migrations add/list" for the BoApi solution, on this machine only. Changes nothing tracked by git.

.DESCRIPTION
  The workspace Directory.Build.* files exclude every migration from compile except the ModelSnapshot files.
  This script compiles only the newest -Keep migrations of each migrations folder (plus the snapshots) into a
  separate build configuration (EfFast), then runs dotnet ef with --no-build against that build.

  The EfFast build lacks the old migrations. Never use it for "database update" on an empty database or for deploying.
  It is written to bin\EfFast, so the normal bin\Debug build is untouched.

.EXAMPLE
  # from anywhere inside the worktree
  .\ef-fast.ps1 -Context TransactionDbContext -Name Add_Something
  .\ef-fast.ps1 -Context MainDbContext -Action list
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('ApiDbContext','TransactionDbContext','TicketingDbContext','TicketingTransactionDbContext','MainDbContext','TicketingCustomerDbContext','LogDbContext')]
    [string]$Context,
    [ValidateSet('add','list')]
    [string]$Action = 'add',
    [string]$Name,
    [int]$Keep = 5,
    [string]$RepoRoot
)

$ErrorActionPreference = 'Stop'
if (-not $RepoRoot) { $RepoRoot = (git rev-parse --show-toplevel).Trim() }
$boApi     = Join-Path $RepoRoot 'BoApi'
$entities  = Join-Path $boApi 'Entities'
$startup   = Join-Path $boApi 'BoApi\BoApi.csproj'
$project   = Join-Path $entities 'Entities.csproj'
if (-not (Test-Path $startup)) { throw "Cannot find $startup. Run inside the worktree or pass -RepoRoot." }
if ($Action -eq 'add' -and -not $Name) { throw '-Name is required for add.' }

$outDirs = @{
    ApiDbContext = 'Migrations'
    TransactionDbContext = 'Migrations/TransactionDb'
    TicketingDbContext = 'Migrations/TicketingDb'
    TicketingTransactionDbContext = 'Migrations/TicketingTransactionDb'
    MainDbContext = 'Migrations/MainDb'
    TicketingCustomerDbContext = 'Migrations/TicketingCustomerDb'
    LogDbContext = 'Migrations/LogDb'
}

# Newest -Keep migrations of every migrations folder (ApiDbContext migrations sit in the Migrations root).
$migRoot = Join-Path $entities 'Migrations'
$files = Get-ChildItem $migRoot -Recurse -Filter '*.cs' |
    Where-Object { $_.Name -match '^\d{14}_' }
$keepFiles = foreach ($g in ($files | Group-Object DirectoryName)) {
    $stamps = $g.Group | ForEach-Object { $_.Name.Substring(0,14) } | Sort-Object -Unique | Select-Object -Last $Keep
    $g.Group | Where-Object { $stamps -contains $_.Name.Substring(0,14) }
}

$props = Join-Path ([IO.Path]::GetTempPath()) 'ef-fast.after.targets'
$items = ($keepFiles | ForEach-Object { "    <Compile Include=""$($_.FullName)"" />" }) -join "`n"
"<Project>`n  <ItemGroup Condition=""'`$(MSBuildProjectName)' == 'Entities'"">`n$items`n  </ItemGroup>`n</Project>" |
    Set-Content -Path $props -Encoding UTF8

Write-Host ("Compiling {0} of {1} migration files (Keep={2} per folder)" -f @($keepFiles).Count, @($files).Count, $Keep)

$sw = [Diagnostics.Stopwatch]::StartNew()
dotnet build $startup -c EfFast --no-restore "-p:CustomAfterMicrosoftCommonTargets=$props" -p:SuppressImplicitGitSourceLink=true -v:q -nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Host ("Build: {0:n0}s" -f $sw.Elapsed.TotalSeconds)

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$sw.Restart()
if ($Action -eq 'add') {
    dotnet ef migrations add $Name --no-build --configuration EfFast --context $Context -p $project -s $startup -o $outDirs[$Context]
} else {
    dotnet ef migrations list --no-build --no-connect --configuration EfFast --context $Context -p $project -s $startup
}
if ($LASTEXITCODE -ne 0) { throw 'dotnet ef failed' }
Write-Host ("dotnet ef {0}: {1:n0}s" -f $Action, $sw.Elapsed.TotalSeconds)
