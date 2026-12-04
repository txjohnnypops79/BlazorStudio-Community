param(
    [string]$Repository = (Split-Path $PSScriptRoot -Parent),
    [string]$Solution = 'BlazorStudio.slnx',
    [switch]$SkipNpm
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $Repository).Path
$output = Join-Path $repo 'artifacts/dependency-audit'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$nugetFile = Join-Path $output 'nuget-audit.json'
& dotnet list (Join-Path $repo $Solution) package --no-restore --vulnerable --include-transitive --format json | Set-Content $nugetFile
if ($LASTEXITCODE -ne 0) { throw 'NuGet vulnerability review did not complete.' }
$report = Get-Content $nugetFile -Raw | ConvertFrom-Json
if ($report.logs | Where-Object { $_.level -in @('error', 'warning') }) { throw 'NuGet audit reported warnings/errors; review the feed result before release.' }
$findings = @()
foreach ($project in $report.projects) { foreach ($framework in $project.frameworks) { foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) { if ($package.vulnerabilities) { $findings += $package } } } }
if (!$SkipNpm) {
    Push-Location (Join-Path $repo 'tests/browser')
    try {
        & npm audit --json | Set-Content (Join-Path $output 'npm-audit.json')
        $npmExit = $LASTEXITCODE
    } finally { Pop-Location }
    $npm = Get-Content (Join-Path $output 'npm-audit.json') -Raw | ConvertFrom-Json
    if ($npmExit -ne 0 -or $npm.error -or $null -eq $npm.metadata) { throw 'npm dependency review failed or found vulnerabilities.' }
}
if ($findings.Count) { throw "NuGet vulnerable packages found: $($findings.id -join ', ')" }
Write-Host 'Enabled dependency advisory checks passed.'
