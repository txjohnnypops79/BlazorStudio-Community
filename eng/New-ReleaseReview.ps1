param(
    [Parameter(Mandatory)][ValidateSet('Community','Pro')][string]$Edition,
    [Parameter(Mandatory)][ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')][string]$Version,
    [ValidatePattern('^[a-f0-9]{40}$')][string]$SourceRevision,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidatePattern('^[a-f0-9]{40}$')][string]$CommunityRevision
)

$ErrorActionPreference = 'Stop'
if ($SourceRevision) {
    $revision = & git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $revision -cne $SourceRevision) { throw 'Review revision does not match the checkout.' }
    $changes = & git status --porcelain
    if ($LASTEXITCODE -ne 0 -or $changes) { throw 'A revision-backed review artifact requires a clean checkout.' }
    if ($Edition -eq 'Pro' -and !$CommunityRevision) { throw 'Professional review artifacts must identify the Community revision.' }
}
$fileName = "BlazorStudio-$Edition-$Version-x64.msi"
$installer = Get-Item -LiteralPath (Join-Path 'artifacts/installer' $fileName)
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Review output already exists. Choose a new folder.' }
$null = New-Item -ItemType Directory -Path $OutputDirectory
Copy-Item -LiteralPath $installer.FullName -Destination $OutputDirectory
$sha256 = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
"$sha256  $fileName" | Set-Content -LiteralPath (Join-Path $OutputDirectory 'SHA256SUMS.txt') -Encoding ascii
[ordered]@{
    Edition = $Edition
    Version = $Version
    Installer = $fileName
    SourceRevision = if ($SourceRevision) { $SourceRevision } else { $null }
    SourceState = if ($SourceRevision) { 'Verified checkout' } else { 'Uncommitted local review' }
    CommunityRevision = $CommunityRevision
    Signature = (Get-AuthenticodeSignature -LiteralPath $installer.FullName).Status.ToString()
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'build-info.json') -Encoding utf8
