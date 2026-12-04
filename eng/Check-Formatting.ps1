$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    & git -c core.safecrlf=false diff --check
    if ($LASTEXITCODE -ne 0) { throw 'Git whitespace check failed.' }
    $files = @(& git ls-files --cached --others --exclude-standard)
    $errors = @()
    foreach ($relative in $files) {
        if ($relative -notmatch '\.(cs|razor|csproj|props|targets|mjs|json|ya?ml|ps1|css)$' -or $relative -match '(^|/)(bin|obj|node_modules|artifacts|App_Data)/' -or $relative -match 'wwwroot/monaco/') { continue }
        $path = Join-Path $repo $relative
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $text = [IO.File]::ReadAllText($path)
        if ($text.Length -gt 0 -and -not $text.EndsWith("`n")) { $errors += "$relative lacks a final newline" }
        if ($text -match '(?m)[\t ]+\r?$') { $errors += "$relative has trailing whitespace" }
    }
    if ($errors.Count) { throw ($errors -join "`n") }
    Write-Host 'Repository text formatting checks passed (whitespace/final newlines).'
} finally { Pop-Location }
