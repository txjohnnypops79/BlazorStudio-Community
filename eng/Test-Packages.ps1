param([string]$Version = '0.1.0-preview.6', [switch]$Browser)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$feed = Join-Path $repo 'artifacts/packages'
$destination = Join-Path ([IO.Path]::GetTempPath()) ('BlazorStudioConsumer-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $repo 'samples/EmbeddedDesignerHost'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
# Copy the complete reference application, never private App_Data or build output.
foreach ($directory in @('Components', 'wwwroot', 'Properties')) { Copy-Item -LiteralPath (Join-Path $source $directory) -Destination $destination -Recurse }
foreach ($file in @('Program.cs', 'SessionDocumentStore.cs', 'FormDemoServices.cs', 'EmbeddedDesignerHost.csproj')) { Copy-Item -LiteralPath (Join-Path $source $file) -Destination $destination }
$project = Join-Path $destination 'EmbeddedDesignerHost.csproj'
[xml]$xml = Get-Content -LiteralPath $project -Raw
$group = $xml.CreateElement('PropertyGroup')
foreach ($pair in @{ UseLocalPackages = 'true'; CandidateVersion = $Version }.GetEnumerator()) { $element = $xml.CreateElement($pair.Key); $element.InnerText = $pair.Value; [void]$group.AppendChild($element) }
[void]$xml.Project.AppendChild($group); $xml.Save($project)
[xml]$nuget = '<configuration><packageSources><clear /></packageSources></configuration>'
$entry = $nuget.CreateElement('add'); $entry.SetAttribute('key', 'review-candidates'); $entry.SetAttribute('value', $feed); [void]$nuget.configuration.packageSources.AppendChild($entry)
$official = $nuget.CreateElement('add'); $official.SetAttribute('key', 'nuget.org'); $official.SetAttribute('value', 'https://api.nuget.org/v3/index.json'); [void]$nuget.configuration.packageSources.AppendChild($official)
$mapping = $nuget.CreateElement('packageSourceMapping')
foreach ($sourceEntry in @{ 'review-candidates' = @('BlazorStudio.*'); 'nuget.org' = @('Microsoft.*', 'System.*') }.GetEnumerator()) {
    $mapped = $nuget.CreateElement('packageSource'); $mapped.SetAttribute('key', $sourceEntry.Key)
    foreach ($pattern in $sourceEntry.Value) { $package = $nuget.CreateElement('package'); $package.SetAttribute('pattern', $pattern); [void]$mapped.AppendChild($package) }
    [void]$mapping.AppendChild($mapped)
}
[void]$nuget.configuration.AppendChild($mapping)
$nuget.Save((Join-Path $destination 'NuGet.Config'))
$cache = Join-Path $destination '.packages'
& dotnet restore $project --packages $cache --configfile (Join-Path $destination 'NuGet.Config')
if ($LASTEXITCODE -ne 0) { throw 'Local-feed consumer restore failed.' }
& dotnet build $project --no-restore --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'Package-reference consumer did not compile.' }
$assets = Get-Content -LiteralPath (Join-Path $destination 'obj/project.assets.json') -Raw | ConvertFrom-Json
$resolved = @($assets.libraries.PSObject.Properties.Name)
foreach ($forbidden in @('BlazorStudio.Core', 'BlazorStudio.Tooling', 'BlazorStudio.Desktop', 'Microsoft.CodeAnalysis', 'Microsoft.EntityFrameworkCore')) { if ($resolved | Where-Object { $_.StartsWith($forbidden + '/', [StringComparison]::Ordinal) }) { throw "Consumer unexpectedly references $forbidden" } }
$candidatePackages = @($resolved | Where-Object { $_.StartsWith('BlazorStudio.', [StringComparison]::Ordinal) })
$unexpected = @($resolved | Where-Object { $_ -notmatch '^(BlazorStudio\.(Contracts|Designer|Forms)|Microsoft\.AspNetCore\.App\.Internal\.Assets)/' })
if ($candidatePackages.Count -ne 3 -or $unexpected.Count -gt 0) { throw "Unexpected package graph: $($resolved -join ', ')" }
New-Item -ItemType Directory -Path (Join-Path $repo 'artifacts/phase6-tests') -Force | Out-Null
@{ Consumer = $destination; Packages = $resolved; Version = $Version } | ConvertTo-Json | Set-Content (Join-Path $repo 'artifacts/phase6-tests/consumer.json')
if ($Browser) {
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    foreach ($argument in @((Join-Path $destination 'bin/Debug/net10.0/EmbeddedDesignerHost.dll'), '--urls', 'http://127.0.0.1:5318', '--contentRoot', $destination)) { $start.ArgumentList.Add($argument) }
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.Environment['ASPNETCORE_ENVIRONMENT'] = 'Development'; $start.Environment['Logging__LogLevel__Default'] = 'Warning'
    $hostProcess = [Diagnostics.Process]::Start($start)
    $stdout = $hostProcess.StandardOutput.ReadToEndAsync(); $stderr = $hostProcess.StandardError.ReadToEndAsync()
    try {
        $ready = $false
        for ($attempt = 0; $attempt -lt 100; $attempt++) {
            if ($hostProcess.HasExited) { throw "Consumer host exited: $($stderr.Result)" }
            try { $reply = Invoke-WebRequest 'http://127.0.0.1:5318/' -TimeoutSec 2; if ($reply.StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 200 }
        }
        if (-not $ready) { throw 'Consumer host did not become ready.' }
        $env:BLAZORSTUDIO_BROWSER_URL = 'http://127.0.0.1:5318'
        Push-Location (Join-Path $repo 'tests/browser')
        try { & npm test; if ($LASTEXITCODE -ne 0) { throw 'Browser tests failed against the package consumer.' } } finally { Pop-Location }
    } finally {
        Remove-Item Env:BLAZORSTUDIO_BROWSER_URL -ErrorAction SilentlyContinue
        if (-not $hostProcess.HasExited) { $hostProcess.Kill($true) }; $hostProcess.WaitForExit()
        ($stdout.Result + $stderr.Result) | Set-Content (Join-Path $repo 'artifacts/phase6-tests/consumer-host.log')
        $hostProcess.Dispose()
    }
}
Write-Host "Independent package-reference application built at $destination"
