param([string]$Payload)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$projects = foreach ($folder in 'src', 'tests', 'samples', 'tools') {
    Get-ChildItem -LiteralPath (Join-Path $root $folder) -Recurse -File -Filter '*.csproj' |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
}

foreach ($project in $projects) {
    [xml]$definition = Get-Content -LiteralPath $project.FullName -Raw
    foreach ($reference in $definition.SelectNodes('//ProjectReference')) {
        $path = [IO.Path]::GetFullPath((Join-Path $project.DirectoryName $reference.Include))
        if (-not $path.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
            -not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Community project reference must resolve inside its checkout: $($project.Name) -> $($reference.Include)"
        }
    }
    foreach ($reference in $definition.SelectNodes('//Reference | //PackageReference')) {
        if ($reference.Include -match '^BlazorStudio\.(Pro(\.|$)|Tooling(\.|$))') {
            throw "Private dependency found in $($project.Name)."
        }
    }
}

if ($Payload) {
    $files = @(Get-ChildItem -LiteralPath $Payload -Recurse -File)
    if (-not ($files.Name -contains 'BlazorStudio.exe') -or -not ($files.Name -contains 'BlazorStudio.RazorWorker.dll')) {
        throw 'The payload must include Studio and the native Razor parser.'
    }
    $forbidden = $files | Where-Object {
        $_.Name -match '^(BlazorStudio\.(Pro(\.|$)|Tooling(\.|$))|Microsoft\.Data\.SqlClient)' -or
        $_.Extension -in '.pdb', '.cs', '.razor', '.csproj', '.wixpdb', '.pfx', '.p12', '.key', '.slnx', '.sln'
    }
    if ($forbidden) { throw "Unexpected files in Community payload: $($forbidden.Name -join ', ')" }
}

Write-Host "Community dependency boundary passed for $(@($projects).Count) projects."
