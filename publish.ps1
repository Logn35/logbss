[CmdletBinding()]
param()

# For this PC: needs .NET 10. For other people use release.ps1.
$ErrorActionPreference = 'Stop'
$destination = Join-Path $PSScriptRoot 'dist'
$app = Join-Path $PSScriptRoot 'src\HiveCalc.App\HiveCalc.App.csproj'
$exe = Join-Path $destination 'HiveCalculator.exe'
$legacy = Join-Path $destination 'logbss.exe'

if (Test-Path -LiteralPath $exe) {
    try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'None').Close() }
    catch { throw 'Close Hive Calculator before publishing over its executable.' }
}

dotnet publish $app -c Release -m:2 -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $destination
if ($LASTEXITCODE -ne 0) { throw "Publishing $([IO.Path]::GetFileName($exe)) failed." }

Copy-Item -Path (Join-Path $PSScriptRoot 'data') -Destination $destination -Recurse -Force

# Examples belong to the program. The folder "layouts" of earlier versions holds hives of the player and is never touched:
# the program copies them to Documents at its first start.
$examples = Join-Path $destination 'examples'
if (Test-Path -LiteralPath $examples) { Remove-Item -LiteralPath $examples -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'examples') -Destination $destination -Recurse

if (Test-Path -LiteralPath $legacy) {
    try {
        [IO.File]::Open($legacy, 'Open', 'ReadWrite', 'None').Close()
        Remove-Item -LiteralPath $legacy -Force
    }
    catch { Write-Output "Kept $legacy because it could not be removed." }
}

Write-Output "Ready at $exe"
