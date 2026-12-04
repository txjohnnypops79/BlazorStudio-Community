param(
    [string]$Project = 'src/BlazorStudio.Desktop/BlazorStudio.Desktop.csproj',
    [string]$Installer = 'installer/Installer.wixproj',
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')][string]$Version = '1.0.1',
    [string]$CommunityRoot,
    [switch]$PassThru
)
$ErrorActionPreference = 'Stop'
$parts = $Version.Split('.') | ForEach-Object { [int]$_ }
if ($parts[0] -gt 255 -or $parts[1] -gt 255 -or $parts[2] -gt 65535) { throw 'Installer version exceeds Windows Installer limits.' }
$buildProperties = @()
if ($CommunityRoot) { $buildProperties += '-p:CommunityRoot=' + [IO.Path]::GetFullPath($CommunityRoot) }
# Build in a fresh folder so an old payload cannot slip into a new installer.
$runId = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$staging = Join-Path (Get-Location) "artifacts/publish-$runId"
dotnet publish $Project -c Release -r win-x64 --self-contained true -p:Version=$Version -p:DebugType=None -o $staging @buildProperties | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
if (Get-ChildItem -LiteralPath $staging -Recurse -File -Filter '*.pdb') {
    throw 'An unexpected symbol file was found in the installer payload.'
}
# WebView2 serves published files directly. Check the HTML links and CSS bundle imports,
# including the fingerprinted styles for referenced Razor libraries.
$webRoot = Join-Path $staging 'wwwroot'
$hostPage = Get-Content -LiteralPath (Join-Path $webRoot 'index.html') -Raw
$assets = [regex]::Matches($hostPage, '(?:href|src)="([^"]+)"') |
    ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne '/' }
$styles = Get-Content -LiteralPath (Join-Path $webRoot 'BlazorStudio.styles.css') -Raw
$assets += [regex]::Matches($styles, "@import '([^']+)'") |
    ForEach-Object { $_.Groups[1].Value }
foreach ($asset in $assets) {
    if (-not (Test-Path -LiteralPath (Join-Path $webRoot $asset) -PathType Leaf)) {
        throw "Desktop asset missing from publish output: $asset"
    }
}
# Fresh WiX working files prevent a rebuild from cleaning a previously built version.
$wixRoot = Join-Path (Get-Location) "artifacts/wix-$runId"
$wixOutput = Join-Path $wixRoot 'out'
$wixIntermediate = Join-Path $wixRoot 'obj'
dotnet build $Installer -c Release -p:PublishDir=$staging -p:InstallerVersion=$Version `
    -p:BaseIntermediateOutputPath=$wixIntermediate/ -p:OutputPath=$wixOutput/ @buildProperties | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'MSI build failed.' }
$msi = @(Get-ChildItem -LiteralPath $wixOutput -Filter '*.msi' -File)
if ($msi.Count -ne 1) { throw 'Expected exactly one MSI from WiX.' }
$output = Join-Path (Get-Location) 'artifacts/installer'
$null = New-Item -ItemType Directory -Path $output -Force
Copy-Item -LiteralPath $msi[0].FullName -Destination $output -Force
Write-Host "Installer: $(Join-Path $output $msi[0].Name)"
if ($PassThru) { $staging }
