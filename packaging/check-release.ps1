# Unpacks a zip and looks for anything of a player or of this PC. Throws with the list of what it found.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Zip, [Parameter(Mandatory)][string]$Root)

$ErrorActionPreference = 'Stop'
$displayName = 'Hive Calculator'
$exe = 'HiveCalculator.exe'
$exeStem = [IO.Path]::GetFileNameWithoutExtension($exe)
$prefix = '^' + [regex]::Escape($displayName) + '/(' + [regex]::Escape($exe) + '|'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$temp = Join-Path ([IO.Path]::GetTempPath()) ('hive-check-' + [guid]::NewGuid().ToString('N'))
[IO.Compression.ZipFile]::ExtractToDirectory($Zip, $temp)
$found = New-Object Collections.Generic.List[string]
try {
    $files = @(Get-ChildItem -LiteralPath $temp -Recurse -File -Force)
    function Get-Hash([string]$path) { (Get-FileHash -LiteralPath $path).Hash }

    # 1. Only known kinds of files at known places.
    foreach ($file in $files) {
        $name = $file.FullName.Substring($temp.Length + 1).Replace('\', '/')
        if ($name -cnotmatch ($prefix + 'README\.txt|CREDITS\.txt|LICENSE|data/[a-z_]+\.json|data/images/(bees|beequips)/[^/]+\.png|examples/examples\.json|examples/[^/]+\.hive\.json)$')) { $found.Add("Unexpected file: $name") }
    }

    # 2. No file of the first player, whatever it is called now.
    $private = @{}
    $places = 'src\HiveCalc.Tests\Layouts', 'layouts', 'dist\layouts', 'research\before-brief15'
    $list = Get-Content -LiteralPath (Join-Path $Root 'examples\examples.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($place in $places) {
        $path = Join-Path $Root $place
        if (!(Test-Path -LiteralPath $path)) { continue }
        Get-ChildItem -LiteralPath $path -Recurse -File -Force | Where-Object { $_.Name -match '\.(hive|reports)\.json(\.bak)?$|^My ' } |
            ForEach-Object { $private[(Get-Hash $_.FullName)] = $_.Name }
    }
    foreach ($file in $files) {
        $hash = Get-Hash $file.FullName
        if ($private.ContainsKey($hash)) { $found.Add("$($file.Name) is a file of a player or a test: $($private[$hash])") }
        if ($file.Name -match '^My |reports\.json$|hives\.json$|discord|recovery|recent|panes|\.bak$|\.pdb$') { $found.Add("Private by its name: $($file.Name)") }
    }

    # 3. No path, user name or token inside. The exe is packed, so the program's own parts are read from the build as well.
    $user = [Environment]::UserName
    $words = @($Root, $Root.Replace('\', '\\'), $Root.Replace('\', '/'), $env:USERPROFILE, $env:USERPROFILE.Replace('\', '\\'), 'ownedId', 'My hive (', 'your gear')
    $token = '[MNO][A-Za-z\d_-]{23,27}\.[A-Za-z\d_-]{6}\.[A-Za-z\d_-]{27,}'
    $build = Join-Path $Root "src\HiveCalc.App\obj\Release\net10.0-windows\win-x64\$exeStem.dll"
    $core = Join-Path $Root 'src\HiveCalc.Core\obj\Release\net10.0\HiveCalc.Core.dll'
    foreach ($part in $build, $core) { if (!(Test-Path -LiteralPath $part)) { throw "Cannot check the program, missing: $part" } }
    $texts = @($files | Where-Object { $_.Extension -ne '.png' } | ForEach-Object { $_.FullName }) + $build + $core
    foreach ($path in $texts) {
        $own = $path -eq $build -or $path -eq $core
        $bytes = [IO.File]::ReadAllBytes($path)
        $views = @([Text.Encoding]::UTF8.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes))
        if ($bytes.Length -gt 1) { $views += [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1) }
        foreach ($text in $views) {
            foreach ($word in $words) {
                # The program itself knows the word ownedId.
                if ($own -and $word -eq 'ownedId') { continue }
                if ($text.IndexOf($word, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found.Add("'$word' in $(Split-Path -Leaf $path)") }
            }
            # Not in the packed exe, where chance makes any short word.
            if ($path -notlike '*.exe') {
                if ($text -match ('(?i)(?<![a-z])' + [regex]::Escape($user) + '(?![a-z])')) { $found.Add("Windows user name in $(Split-Path -Leaf $path)") }
                if ($text -match '(?i)[a-z]:\\{1,2}(users|documents)') { $found.Add("Absolute path in $(Split-Path -Leaf $path)") }
                if ($text -cmatch $token) { $found.Add("A token in $(Split-Path -Leaf $path)") }
            }
        }
    }

    # 4. What must be there.
    foreach ($name in $exe, 'README.txt', 'CREDITS.txt', 'LICENSE', 'data\bees.json', 'data\version.json', 'examples\examples.json') {
        if (!(Test-Path -LiteralPath (Join-Path $temp "$displayName\$name"))) { $found.Add("Missing: $name") }
    }
    if (@($files | Where-Object { $_.Name -like '*.hive.json' }).Count -ne @($list.hives).Count) { $found.Add('Not every example is there.') }
}
finally { Remove-Item -LiteralPath $temp -Recurse -Force }
if ($found.Count -gt 0) { throw "The zip may not go out:`n" + (($found | Select-Object -Unique) -join "`n") }
Write-Output "Checked: $($files.Count) files, nothing private."
