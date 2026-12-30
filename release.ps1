# Builds release\hive-calculator-<version>.zip, which runs on a PC without .NET. Fails if anything private is in it.
[CmdletBinding()]
param([switch]$Draft)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$displayName = 'Hive Calculator'
$slug = 'hive-calculator'
if (!$Draft) {
    $changed = git -C $root status --porcelain --untracked-files=no
    if ($LASTEXITCODE -ne 0) { throw 'Could not check the Git working tree.' }
    if ($changed) { throw 'Tracked files have uncommitted changes. Use -Draft for a test zip.' }
}
$release = Join-Path $root 'release'
$stage = Join-Path $release 'stage'
$folder = Join-Path $stage $displayName
$app = Join-Path $root 'src\HiveCalc.App\HiveCalc.App.csproj'
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'src\Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$game = Get-Content -LiteralPath (Join-Path $root 'data\version.json') -Raw | ConvertFrom-Json
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'No version number in src\Directory.Build.props.' }

$changelog = Get-Content -LiteralPath (Join-Path $root 'CHANGELOG.md') -Raw -Encoding UTF8
$versions = [regex]::Matches($changelog, '(?m)^## ' + [regex]::Escape($version) + ' - \d{4}-\d{2}-\d{2}[ \t]*\r?$')
if ($versions.Count -ne 1) { throw "Expected one changelog section for version $version." }
$start = $versions[0].Index + $versions[0].Length
$notes = (($changelog.Substring($start) -csplit '(?m)^## ', 2)[0]).Trim()
if ($notes -notmatch '(?m)^- \S') { throw "The changelog section for version $version is empty." }

function Remove-Stage {
    $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
    if ($resolvedStage -ne [IO.Path]::GetFullPath((Join-Path $root 'release\stage')) -or
        ((Get-Item -LiteralPath $release).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ((Get-Item -LiteralPath $stage).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected release staging folder.' }
    Remove-Item -LiteralPath $resolvedStage -Recurse -Force
}
if ((Test-Path -LiteralPath $release) -and ((Get-Item -LiteralPath $release).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unexpected release folder.'
}
if (Test-Path -LiteralPath $stage) { Remove-Stage }
New-Item -ItemType Directory -Force -Path $folder | Out-Null

Write-Output "Building version $version..."
dotnet publish $app -c Release -r win-x64 --self-contained true -m:2 -p:UpdateReleaseBuild=true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$root=/hive" -p:SatelliteResourceLanguages=en -o $folder
if ($LASTEXITCODE -ne 0) { throw "Publishing $displayName failed." }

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

Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $folder

$zip = Join-Path $release "$slug-$version.zip"
$stagedZip = Join-Path $stage 'draft.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $stagedZip, [IO.Compression.CompressionLevel]::Optimal, $true)

& (Join-Path $root 'packaging\check-release.ps1') -Zip $stagedZip -Root $root
Move-Item -LiteralPath $stagedZip -Destination $zip -Force
Remove-Stage
$notesFile = Join-Path $release "$slug-$version-notes.md"
[IO.File]::WriteAllText($notesFile, $notes + [Environment]::NewLine, (New-Object Text.UTF8Encoding($false)))
Write-Output "Ready: $zip, $([math]::Round((Get-Item -LiteralPath $zip).Length / 1MB)) MB"
