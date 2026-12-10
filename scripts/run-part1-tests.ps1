# Windows equivalent of run-part1-tests.sh. Run from any folder: powershell -File scripts\run-part1-tests.ps1
param([string]$OutDir = "", [int]$Port = 5000)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ($OutDir -eq "") { $OutDir = Join-Path $root "evidence\part-1" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

dotnet build (Join-Path $root "MiniArena.sln") -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$serverDll = Join-Path $root "src\MiniArena.Server\bin\Release\net8.0\MiniArena.Server.dll"
$harnessDll = Join-Path $root "tests\MiniArena.TestHarness\bin\Release\net8.0\MiniArena.TestHarness.dll"
$server = Start-Process dotnet -ArgumentList "`"$serverDll`" --config `"$(Join-Path $root 'config\node-a.json')`" --port $Port --standalone true" `
    -RedirectStandardOutput (Join-Path $OutDir "server-test-run.log") -PassThru -NoNewWindow
Start-Sleep -Seconds 2
try {
    dotnet $harnessDll --port $Port --suite part1 --report (Join-Path $OutDir "test-results.md") | Tee-Object (Join-Path $OutDir "harness-output.txt")
    $status = $LASTEXITCODE
}
finally {
    Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
}
exit $status
