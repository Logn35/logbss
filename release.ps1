# Builds release\HiveCalculator-<version>.zip, which runs on a PC without .NET. Fails if anything private is in it.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$release = Join-Path $root 'release'
$stage = Join-Path $release 'stage'
$folder = Join-Path $stage 'Hive Calculator'
$app = Join-Path $root 'src\HiveCalc.App\HiveCalc.App.csproj'
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'src\Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$game = Get-Content -LiteralPath (Join-Path $root 'data\version.json') -Raw | ConvertFrom-Json
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'No version number in src\Directory.Build.props.' }

if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $folder | Out-Null

Write-Output "Building version $version..."
dotnet publish $app -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$root=/hive" -p:SatelliteResourceLanguages=en -o $folder
if ($LASTEXITCODE -ne 0) { throw 'Publishing Hive Calculator failed.' }

# Only what the program reads. Notes for developers stay here.
$data = Join-Path $root 'data'
Get-ChildItem -LiteralPath $data -Recurse -File |
    Where-Object { $_.Extension -eq '.json' -or $_.FullName -like (Join-Path $data 'images\*') } |
    ForEach-Object {
        $target = Join-Path (Join-Path $folder 'data') $_.FullName.Substring($data.Length + 1)
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $target
    }
# Only hives in the list are examples.
$examples = Join-Path $root 'examples'
New-Item -ItemType Directory -Path (Join-Path $folder 'examples') | Out-Null
Copy-Item -LiteralPath (Join-Path $examples 'examples.json') -Destination (Join-Path $folder 'examples')
foreach ($hive in (Get-Content -LiteralPath (Join-Path $examples 'examples.json') -Raw -Encoding UTF8 | ConvertFrom-Json).hives) {
    Copy-Item -LiteralPath (Join-Path $examples $hive.file) -Destination (Join-Path $folder 'examples')
}
foreach ($name in 'README.txt', 'CREDITS.txt') {
    $text = (Get-Content -LiteralPath (Join-Path $root "packaging\$name") -Raw -Encoding UTF8).
        Replace('{VERSION}', $version).Replace('{GAMEDATE}', $game.gameDate) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText((Join-Path $folder $name), $text, (New-Object Text.UTF8Encoding($true)))
}

$zip = Join-Path $release "HiveCalculator-$version.zip"
$draft = Join-Path $stage 'draft.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $draft, [IO.Compression.CompressionLevel]::Optimal, $true)

& (Join-Path $root 'packaging\check-release.ps1') -Zip $draft -Root $root
Move-Item -LiteralPath $draft -Destination $zip -Force
Remove-Item -LiteralPath $stage -Recurse -Force
Write-Output "Ready: $zip, $([math]::Round((Get-Item -LiteralPath $zip).Length / 1MB)) MB"
