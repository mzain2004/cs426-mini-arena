# Windows equivalent of run-part2-tests.sh: powershell -File scripts\run-part2-tests.ps1
param([string]$OutDir = "", [int]$Port = 5000, [int]$LoadSeconds = 60, [int]$ShortMatchSeconds = 8)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ($OutDir -eq "") { $OutDir = Join-Path $root "evidence\part-2" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

dotnet build (Join-Path $root "MiniArena.sln") -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$serverDll = Join-Path $root "src\MiniArena.Server\bin\Release\net8.0\MiniArena.Server.dll"
$harnessDll = Join-Path $root "tests\MiniArena.TestHarness\bin\Release\net8.0\MiniArena.TestHarness.dll"
$config = Join-Path $root "config\node-a.json"

function Run-Phase([int]$MatchSeconds, [string]$Suites, [string]$Name) {
    $server = Start-Process dotnet -ArgumentList "`"$serverDll`" --config `"$config`" --port $Port --standalone true --match-seconds $MatchSeconds" `
        -RedirectStandardOutput (Join-Path $OutDir "server-$Name.log") -PassThru -NoNewWindow
    Start-Sleep -Seconds 2
    try {
        dotnet $harnessDll --port $Port --suite $Suites --load-seconds $LoadSeconds --report (Join-Path $OutDir "test-results-$Name.md") |
            Tee-Object (Join-Path $OutDir "harness-output-$Name.txt")
        return $LASTEXITCODE
    }
    finally {
        Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
    }
}

$a = Run-Phase 900 "part1,part2" "main"
$b = Run-Phase $ShortMatchSeconds "match" "match"
if ($a -ne 0 -or $b -ne 0) { exit 1 }
exit 0
