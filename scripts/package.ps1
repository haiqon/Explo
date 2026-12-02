# Explo, MIT License. See LICENSE.
# Release packages, written to dist\:
#   Explo-<version>-win-x64-setup.exe     per-user installer (no administrator rights), installer\Explo.Setup
#   Explo-<version>-win-x64-portable.zip  unzip anywhere; settings stay in the Data folder beside Explo.exe
#   Explo-<version>-linux-x64.tar.gz      unpack and run ./Explo (executable bit set in the archive)
# By default all three are self-contained: they carry the .NET 10 runtime (and the setup its Windows
# Desktop part), so nothing needs to be installed first. The first run downloads .NET's runtime packs
# from NuGet. -FrameworkDependent makes smaller packages that need the .NET 10 runtime installed
# (Windows: the .NET Desktop Runtime 10 for the setup program, the .NET Runtime 10 for Explo).
#   powershell -File scripts\package.ps1 [-FrameworkDependent] [-SkipNative] [-SkipLinux]
param(
    [switch]$FrameworkDependent,
    [switch]$SkipNative,
    [switch]$SkipLinux
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root "dist"
$work = Join-Path $dist "work"

$props = Get-Content (Join-Path $root "Directory.Build.props") -Raw
$version = ([regex]'<VersionPrefix>(.*?)</VersionPrefix>').Match($props).Groups[1].Value
$suffix = ([regex]'<VersionSuffix>(.*?)</VersionSuffix>').Match($props).Groups[1].Value
if ($suffix) { $version = "$version-$suffix" }
# Explo is published ReadyToRun: compiled ahead of time, so it starts without a burst of JIT work.
# Self-contained single files are not compressed: a compressed bundle is unpacked into memory at every start
# (measured: 213 MB private memory instead of 142), and the zip and the setup compress them anyway. Untrimmed,
# because Avalonia, COM interop and the setup's shortcut code use reflection.
$runtime = if ($FrameworkDependent) { @("--self-contained", "false") } else { @("--self-contained", "true") }
Write-Host ("Explo $version, " + $(if ($FrameworkDependent) { "framework-dependent" } else { "self-contained" }))

if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work | Out-Null
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

if (-not $SkipNative) {
    & powershell -ExecutionPolicy Bypass -File (Join-Path $root "native\build.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Native build failed" }
}

# A zip with '/' between folders, as the format requires: Windows PowerShell 5.1's ZipFile.CreateFromDirectory
# writes '\', which unzip on macOS and Linux and Explo's updater before 0.2.2 read as part of the name.
function New-Zip([string]$folder, [string]$path, [string]$prefix) {
    if (Test-Path $path) { Remove-Item -Force $path }
    $base = (Resolve-Path $folder).Path.TrimEnd('\') + '\'
    $z = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in Get-ChildItem $folder -Recurse -File | Sort-Object FullName) {
            $name = $prefix + $f.FullName.Substring($base.Length).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $f.FullName, $name, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $z.Dispose() }
}

function Publish([string]$rid, [string]$out) {
    # One Explo executable holding the managed code; native libraries (Skia, HarfBuzz, ANGLE, the storage
    # engine) and the license texts stay beside it as files.
    dotnet publish (Join-Path $root "src\Explo.App\Explo.App.csproj") -c Release -r $rid @runtime `
        -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false -nologo -v q -o $out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish $rid failed" }
}

# ---------- Windows ----------
$win = Join-Path $work "win-x64"
Publish "win-x64" $win
if (-not (Test-Path (Join-Path $win "Explo.Native.dll"))) { Write-Warning "Explo.Native.dll is missing: the Windows build will scan with the managed walk only." }

# Setup: the published folder as a zip, embedded into installer\Explo.Setup.
$payload = Join-Path $work "payload.zip"
New-Zip $win $payload ""
$setupOut = Join-Path $work "setup"
# The setup runs for a few seconds: its own bundle stays compressed (smaller download, memory doesn't matter).
$setupRuntime = if ($FrameworkDependent) { $runtime } else { $runtime + "-p:EnableCompressionInSingleFile=true" }
dotnet publish (Join-Path $root "installer\Explo.Setup\Explo.Setup.csproj") -c Release -r win-x64 @setupRuntime `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none "-p:ExploPayload=$payload" -nologo -v q -o $setupOut
if ($LASTEXITCODE -ne 0) { throw "Setup publish failed" }
$setup = Join-Path $dist "Explo-$version-win-x64-setup.exe"
Copy-Item (Join-Path $setupOut "Explo-Setup.exe") $setup -Force

# Portable: the same folder plus the marker that keeps settings beside the executable.
$name = "Explo-$version-win-x64-portable"
$portable = Join-Path $work $name
Copy-Item $win $portable -Recurse
Set-Content -Path (Join-Path $portable "Explo.portable") -Encoding ASCII -Value @(
    "This file makes this copy of Explo portable: its settings, workspaces and rules are kept in the",
    "Data folder next to Explo.exe instead of %LOCALAPPDATA%\Explo. Delete it to use the per-user folder.")
$zip = Join-Path $dist "$name.zip"
New-Zip $portable $zip "$name/"

# ---------- Linux ----------
# A ustar archive written here, so the executable bit is set without needing tar or WSL on Windows.
function Write-TarGz([string]$folder, [string]$prefix, [string]$path, [string[]]$executables) {
    $enc = [Text.Encoding]::ASCII
    $fs = [IO.File]::Create($path)
    $gz = New-Object IO.Compression.GZipStream($fs, [IO.Compression.CompressionLevel]::Optimal)
    function Header([string]$entry, [long]$size, [string]$mode, [char]$type) {
        if ($entry.Length -gt 99) { throw "Name too long for ustar: $entry" }
        $h = New-Object byte[] 512
        $enc.GetBytes($entry).CopyTo($h, 0)
        $enc.GetBytes($mode.PadLeft(7, '0')).CopyTo($h, 100)
        $enc.GetBytes("0000000").CopyTo($h, 108); $enc.GetBytes("0000000").CopyTo($h, 116)
        $enc.GetBytes([Convert]::ToString($size, 8).PadLeft(11, '0')).CopyTo($h, 124)
        $mtime = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        $enc.GetBytes([Convert]::ToString($mtime, 8).PadLeft(11, '0')).CopyTo($h, 136)
        $h[156] = [byte]$type
        $enc.GetBytes("ustar").CopyTo($h, 257); $h[263] = 48; $h[264] = 48
        for ($i = 148; $i -lt 156; $i++) { $h[$i] = 32 }
        $sum = 0; foreach ($b in $h) { $sum += $b }
        $enc.GetBytes([Convert]::ToString($sum, 8).PadLeft(6, '0')).CopyTo($h, 148); $h[154] = 0; $h[155] = 32
        $gz.Write($h, 0, 512)
    }
    Header "$prefix/" 0 "755" '5'
    $base = (Resolve-Path $folder).Path.TrimEnd('\') + '\'
    foreach ($d in Get-ChildItem $folder -Recurse -Directory | Sort-Object FullName) {
        Header ("$prefix/" + $d.FullName.Substring($base.Length).Replace('\', '/') + "/") 0 "755" '5'
    }
    foreach ($f in Get-ChildItem $folder -Recurse -File | Sort-Object FullName) {
        $rel = $f.FullName.Substring($base.Length).Replace('\', '/')
        $mode = if ($executables -contains $rel) { "755" } else { "644" }
        Header "$prefix/$rel" $f.Length $mode '0'
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        $gz.Write($bytes, 0, $bytes.Length)
        $pad = (512 - ($bytes.Length % 512)) % 512
        if ($pad) { $gz.Write((New-Object byte[] $pad), 0, $pad) }
    }
    $end = New-Object byte[] 1024; $gz.Write($end, 0, 1024)
    $gz.Dispose(); $fs.Dispose()
}

if (-not $SkipLinux) {
    $lin = Join-Path $work "linux-x64"
    Publish "linux-x64" $lin
    $tgz = Join-Path $dist "Explo-$version-linux-x64.tar.gz"
    Write-TarGz $lin "Explo-$version-linux-x64" $tgz @("Explo")
}

Get-ChildItem $dist -File | Select-Object Name, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
