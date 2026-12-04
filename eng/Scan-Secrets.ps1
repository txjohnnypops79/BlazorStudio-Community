param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$ReportDirectory,
    [string]$Scanner
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = (Resolve-Path -LiteralPath $Repository).Path
$reportRoot = [IO.Path]::GetFullPath($ReportDirectory)
$null = New-Item -ItemType Directory -Path $reportRoot -Force
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('StudioSecretScan-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $scratch

try {
    if (!$Scanner) {
        # CI uses the pinned Windows x64 release. Verify its official GitHub asset digest before execution.
        $archive = Join-Path $scratch 'gitleaks.zip'
        $version = '8.30.0'
        $digest = '54FE94F644B832DD08E8C3A5915EFB3BFA862386D59FB27CA0792CB687A83573'
        Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/gitleaks/gitleaks/releases/download/v$version/gitleaks_${version}_windows_x64.zip" -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $digest) { throw 'Gitleaks archive failed checksum verification.' }
        $tool = Join-Path $scratch 'tool'
        Expand-Archive -LiteralPath $archive -DestinationPath $tool
        $Scanner = Join-Path $tool 'gitleaks.exe'
    } else { $Scanner = (Resolve-Path -LiteralPath $Scanner).Path }

    # Include staged and untracked source. Leave out ignored test output, vaults, and build artifacts.
    $snapshot = Join-Path $scratch 'snapshot'
    $null = New-Item -ItemType Directory -Path $snapshot
    $paths = (& git -C $repositoryRoot -c core.quotepath=false ls-files -z --cached --others --exclude-standard) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw 'Unable to enumerate the repository snapshot.' }
    foreach ($relativePath in $paths.Split([char]0) | Where-Object { $_ } | Sort-Object -Unique) {
        $source = [IO.Path]::GetFullPath((Join-Path $repositoryRoot $relativePath))
        if (!$source.StartsWith($repositoryRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'A snapshot path escaped the repository.'
        }
        if (!(Test-Path -LiteralPath $source -PathType Leaf)) { continue }
        $entry = Get-Item -LiteralPath $source -Force
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Review linked source before scanning: $relativePath" }
        for ($parent = $entry.Directory; $parent.FullName -ne $repositoryRoot; $parent = $parent.Parent) {
            if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Review linked source directory before scanning: $relativePath" }
        }
        $destination = Join-Path $snapshot $relativePath
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
        Copy-Item -LiteralPath $source -Destination $destination
    }

    $scans = @(@{ Mode = 'dir'; Name = 'snapshot'; Source = $snapshot; Extra = @() })
    $references = & git -C $repositoryRoot for-each-ref '--format=%(refname)'
    if ($LASTEXITCODE -ne 0) { throw 'Unable to enumerate Git references.' }
    if ($references) { $scans += @{ Mode = 'git'; Name = 'history'; Source = $repositoryRoot; Extra = @('--log-opts=--all') } }
    else { Write-Host 'No Git revisions in this checkout. Scanned its source snapshot only.' }

    $reviewedVendorMatches = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'security/vendor-false-positives.json') -Raw | ConvertFrom-Json
    $findings = 0
    foreach ($scan in $scans) {
        $report = Join-Path $reportRoot ($scan.Name + '.json')
        $extra = $scan.Extra
        & $Scanner $scan.Mode --redact=100 --no-banner --log-level error --exit-code 23 --report-format json --report-path $report @extra $scan.Source
        $code = $LASTEXITCODE
        if ($code -ne 0 -and $code -ne 23) { throw "Gitleaks could not complete $($scan.Name) scan (exit $code)." }
        $results = @(Get-Content -LiteralPath $report -Raw | ConvertFrom-Json | Where-Object { $_ })
        $unreviewed = 0
        foreach ($result in $results) {
            $file = $result.File.Replace('\', '/')
            $prefix = $snapshot.Replace('\', '/') + '/'
            if ($file.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { $file = $file.Substring($prefix.Length) }
            $match = $reviewedVendorMatches | Where-Object { $_.file -ceq $file -and $_.rule -ceq $result.RuleID -and $_.line -eq $result.StartLine }
            if ($match) {
                # An exception applies only to the exact upstream blob, including when scanning history.
                $blob = if ($result.Commit) { & git -C $repositoryRoot rev-parse --verify "$($result.Commit):$file" }
                else { & git hash-object --no-filters -- (Join-Path $snapshot $file) }
                if ($LASTEXITCODE -eq 0 -and $blob -ceq $match.blob) { continue }
            }
            $unreviewed++
        }
        $findings += $unreviewed
        Write-Host "$($scan.Name) scan returned $unreviewed unreviewed finding(s) and $($results.Count - $unreviewed) verified vendor match(es)."
    }
    if ($findings) { throw 'Potential credential findings require review.' }
} finally {
    # Remove only the unique directory created by this invocation.
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $resolved = (Resolve-Path -LiteralPath $scratch).Path
    if ($resolved.StartsWith($tempRoot + [IO.Path]::DirectorySeparatorChar + 'StudioSecretScan-', [StringComparison]::OrdinalIgnoreCase) -and
        !((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
