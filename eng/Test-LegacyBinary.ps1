param([Parameter(Mandatory)][string]$LegacyDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$legacy = (Resolve-Path -LiteralPath $LegacyDirectory).Path
$output = Join-Path $repo 'artifacts/phase6-tests/legacy-probe'
& dotnet build (Join-Path $PSScriptRoot 'compatibility/LegacyProbe.csproj') "-p:LegacyReferenceDirectory=$legacy" -o $output --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'Compiling against the retained legacy assemblies failed.' }
$probe = Join-Path $output 'LegacyProbe.dll'; $before = (Get-FileHash -LiteralPath $probe).Hash
foreach ($name in @('Designer','Forms','Contracts')) { Copy-Item -LiteralPath (Join-Path $repo "src/BlazorStudio.$name/bin/Debug/net10.0/BlazorStudio.$name.dll") -Destination $output -Force }
& dotnet $probe
if ($LASTEXITCODE -ne 0) { throw 'The old compiled probe failed with the new deployment dependencies.' }
if ((Get-FileHash -LiteralPath $probe).Hash -ne $before) { throw 'Probe was unexpectedly recompiled/replaced.' }
Write-Host "Unchanged legacy consumer SHA256: $before"
