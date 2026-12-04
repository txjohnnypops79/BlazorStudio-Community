param([string]$Instance = 'StudioStockCourse')
$ErrorActionPreference = 'Stop'
if ($Instance -notmatch '^StudioStockCourse[A-Za-z0-9_]*$') { throw 'Use a dedicated StudioStockCourse instance, not an existing business server.' }
$localDb = 'C:\Program Files\Microsoft SQL Server\150\Tools\Binn\SqlLocalDB.exe'
if (-not (Test-Path -LiteralPath $localDb)) { throw 'Install SQL Server LocalDB or adapt the tutorial for your own disposable SQL Server.' }
$sqlcmd = (Get-Command sqlcmd -ErrorAction Stop).Source
$instances = @(& $localDb info | ForEach-Object { $_.Trim() })
if ($Instance -notin $instances) { & $localDb create $Instance '15.0' -s }
else { & $localDb start $Instance }
if ($Instance -notin @(& $localDb info | ForEach-Object { $_.Trim() })) { throw 'Could not create LocalDB instance.' }
$server = "(localdb)\$Instance"
# This creates only the teaching database on the dedicated local instance.
& $sqlcmd -S $server -E -C -b -d master -Q "IF DB_ID(N'StudioStockTutorial') IS NULL CREATE DATABASE [StudioStockTutorial];"
if ($LASTEXITCODE -ne 0) { throw 'Could not create tutorial database.' }
& $sqlcmd -S $server -E -C -b -d StudioStockTutorial -i (Join-Path $PSScriptRoot '04-StockDatabase\database.sql')
if ($LASTEXITCODE -ne 0) { throw 'No initialization performed. The table may already exist; inspect the message above.' }
Write-Output "Ready: $server / StudioStockTutorial"
Write-Output "ConnectionStrings__StockDatabase = Server=$server;Database=StudioStockTutorial;Integrated Security=true;Encrypt=true;TrustServerCertificate=false"
