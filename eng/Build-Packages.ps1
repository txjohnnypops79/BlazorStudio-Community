param([string]$Version = '0.1.0-preview.6', [string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$output = Join-Path $repo 'artifacts/packages'
New-Item -ItemType Directory -Path $output -Force | Out-Null
foreach ($name in @('Contracts', 'Designer', 'Forms', 'Forms.SqlServer')) {
    & dotnet pack (Join-Path $repo "src/BlazorStudio.$name/BlazorStudio.$name.csproj") -c $Configuration -o $output "-p:PackageVersion=$Version" --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Packing $name failed." }
}
Write-Host "Created local review packages in $output. License/ownership/release approval remain required."
