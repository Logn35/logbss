[CmdletBinding()]
param()

# For this PC: needs .NET 10. For other people use release.ps1.
$ErrorActionPreference = 'Stop'
$destination = Join-Path $PSScriptRoot 'dist'
$app = Join-Path $PSScriptRoot 'src\HiveCalc.App\HiveCalc.App.csproj'
$exe = Join-Path $destination 'HiveCalculator.exe'

# A running program is never closed. Its file gets another name, and the open window goes on with it.
Get-ChildItem -LiteralPath $destination -Filter 'HiveCalculator.old*.exe' -ErrorAction SilentlyContinue | ForEach-Object {
    $name = $_.Name
    try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop } catch { Write-Output "Still in use: $name" }
}
if (Test-Path -LiteralPath $exe) {
    $locked = $false
    try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'None').Close() } catch { $locked = $true }
    if ($locked) {
        $old = 'HiveCalculator.old.exe'
        for ($i = 2; Test-Path -LiteralPath (Join-Path $destination $old); $i++) { $old = "HiveCalculator.old$i.exe" }
        Rename-Item -LiteralPath $exe -NewName $old
        Write-Output "The program is open. Its file is now $old, delete it later."
    }
}

dotnet publish $app -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $destination
if ($LASTEXITCODE -ne 0) { throw "Publishing Hive Calculator failed." }

Copy-Item -Path (Join-Path $PSScriptRoot 'data') -Destination $destination -Recurse -Force

# Examples belong to the program. The folder "layouts" of earlier versions holds hives of the player and is never touched:
# the program copies them to Documents at its first start.
$examples = Join-Path $destination 'examples'
if (Test-Path -LiteralPath $examples) { Remove-Item -LiteralPath $examples -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'examples') -Destination $destination -Recurse

Write-Output "Ready at $exe"
