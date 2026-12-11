# Build with Windows' .NET Framework compiler; no downloads or administrator rights.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw 'Windows x64 .NET Framework 4.7.2 or newer with csc.exe is required.' }
$dist = Join-Path $root 'dist'
$null = New-Item -ItemType Directory -Force $dist
$plugin = Join-Path $root 'plugin'
$exe = Join-Path $dist 'VoicemeeterDeck.exe'
$src = @(Get-ChildItem (Join-Path $root 'src\*.cs') -File | ForEach-Object FullName)
$flags = @('/nologo','/platform:x64','/optimize+','/warnaserror+','/codepage:65001','/r:System.Web.Extensions.dll')
& $csc @flags /target:exe "/out:$exe" @src
if ($LASTEXITCODE) {throw 'Plugin compilation failed.'}
$testExe = Join-Path $dist 'ActionTests.exe'
& $csc @flags /target:exe /main:OpenDeckVoicemeeter.ActionTests "/out:$testExe" @src (Join-Path $root 'tests\ActionTests.cs')
if ($LASTEXITCODE) {throw 'Test compilation failed.'}
& $testExe
if ($LASTEXITCODE) {throw 'Action tests failed.'}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$version = (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $plugin 'manifest.json') | ConvertFrom-Json).Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid manifest version.' }
$archive = Join-Path $dist "Voicemeeter-OpenDeck-$version-Windows-x64.streamDeckPlugin"
$prefix = 'com.local.voicemeeter.sdPlugin/'
$files = @(Get-Item (Join-Path $plugin 'manifest.json')) + @(Get-ChildItem (Join-Path $plugin 'icons'),(Join-Path $plugin 'pi') -Recurse -File)
$zip = [IO.Compression.ZipArchive]::new([IO.File]::Open($archive,[IO.FileMode]::Create), [IO.Compression.ZipArchiveMode]::Create, $false)
try {
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($plugin.Length + 1).Replace('\','/')
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$prefix+$rel)
    }
    $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$exe,$prefix+'VoicemeeterDeck.exe')
} finally { $zip.Dispose() }
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    $reader = [IO.StreamReader]::new($zip.GetEntry($prefix+'manifest.json').Open())
    try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    $gain = $manifest.Actions | Where-Object UUID -eq 'com.local.voicemeeter.gain'
    if ($gain.Controllers -notcontains 'Encoder' -or $gain.Controllers -notcontains 'Keypad' -or !$gain.Encoder.layout) { throw 'Packaged gain action must support both buttons and dials.' }
    if (!$gain.DisableAutomaticStates -or $gain.States.Count -ne 2 -or $gain.States[0].Image -ne 'icons/gain' -or $gain.States[1].Image -ne 'icons/mute') { throw 'Packaged gain action must expose normal and muted states.' }
    $mute = $manifest.Actions | Where-Object UUID -eq 'com.local.voicemeeter.mute'
    if (!$mute.DisableAutomaticStates -or $mute.States.Count -ne 2 -or $mute.States[0].Image -ne 'icons/unmute' -or $mute.States[1].Image -ne 'icons/mute') { throw 'Packaged mute action must expose normal and muted states.' }
    $required = @('manifest.json',$manifest.CodePath,$manifest.PropertyInspectorPath,($manifest.Icon+'.png'),($manifest.CategoryIcon+'.png'),'icons/unmute@2x.png')
    foreach($a in $manifest.Actions){$required += $a.Icon+'.png';foreach($st in $a.States){$required += $st.Image+'.png'}}
    foreach ($path in $required){if(!$zip.GetEntry($prefix+$path)){throw "Missing package entry: $path"}}
    Write-Output ("Verified {0} entries in {1}" -f $zip.Entries.Count,$archive)
} finally { $zip.Dispose() }

# Keep the source archive rebuildable without capturing dist (including itself).
$sourceArchive = Join-Path $dist "OpenDeck-Voicemeeter-$version-source.zip"
$sourceFiles = @(Get-Item (Join-Path $root 'README.md'),(Join-Path $root 'build.ps1')) + $files + @(Get-ChildItem (Join-Path $root 'src'),(Join-Path $root 'tests') -Recurse -File)
$zip = [IO.Compression.ZipArchive]::new([IO.File]::Open($sourceArchive,[IO.FileMode]::Create), [IO.Compression.ZipArchiveMode]::Create, $false)
try {
    foreach ($f in $sourceFiles) {
        $rel = $f.FullName.Substring($root.Length + 1).Replace('\','/')
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$f.FullName,$rel)
    }
} finally { $zip.Dispose() }
$zip = [IO.Compression.ZipFile]::OpenRead($sourceArchive)
try {
    foreach ($f in $sourceFiles) {
        $rel = $f.FullName.Substring($root.Length + 1).Replace('\','/')
        $entry = $zip.GetEntry($rel)
        if (!$entry -or $entry.Length -ne $f.Length) { throw "Invalid source archive entry: $rel" }
    }
    Write-Output ("Verified {0} entries in {1}" -f $zip.Entries.Count,$sourceArchive)
} finally { $zip.Dispose() }
