# Explo, MIT License. See LICENSE.
# Builds Explo.Native.dll (+ import .lib + .pdb) and tests\native_smoke.exe into native\build\.
# Usage: powershell -ExecutionPolicy Bypass -File native\build.ps1 [-Debug]
# Compiler flags follow WarpTree's build.bat (/O2 /Oi /GL /Gy /W3 /EHsc /std:c++20 /utf-8 /MT /Zi),
# minus /arch:AVX2 so the DLL runs on any x64 CPU.
param([switch]$Debug)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here 'build'
$obj = Join-Path $out 'obj'
New-Item -ItemType Directory -Force $obj, (Join-Path $out 'obj_test') | Out-Null

# Locate the MSVC x64 environment unless cl.exe is already on PATH.
if (-not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $vcvars = 'C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat'
    if (-not (Test-Path $vcvars)) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (Test-Path $vswhere) {
            $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
            if ($vs) { $vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat' }
        }
    }
    if (-not (Test-Path $vcvars)) { throw 'Visual Studio C++ x64 tools not found' }
    # vcvars64.bat probes for vswhere.exe on PATH and prints a harmless error when it is absent
    $envDump = cmd /c "`"$vcvars`" >nul 2>nul && set"
    if ($LASTEXITCODE -ne 0) { throw "vcvars64.bat failed" }
    foreach ($line in $envDump) { if ($line -match '^([^=]+)=(.*)$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] } }
}

$src = Join-Path $here 'Explo.Native\src'
$inc = Join-Path $here 'Explo.Native\include'
$common = @('/nologo', '/W3', '/EHsc', '/std:c++20', '/utf-8', '/MT', '/Zi', '/DUNICODE', '/D_UNICODE', '/DNOMINMAX')
if ($Debug) { $common = @('/nologo', '/W3', '/EHsc', '/std:c++20', '/utf-8', '/MTd', '/Zi', '/Od', '/DUNICODE', '/D_UNICODE', '/DNOMINMAX') }
$opt = if ($Debug) { @() } else { @('/O2', '/Oi', '/GL', '/Gy') }
$ltcg = if ($Debug) { @() } else { @('/LTCG', '/OPT:REF', '/OPT:ICF') }

$engine = 'scan.cpp', 'scan_mft.cpp', 'scan_walk.cpp', 'model.cpp', 'search.cpp', 'explo_api.cpp' | ForEach-Object { Join-Path $src $_ }

Write-Host '== Explo.Native.dll'
& cl.exe @common @opt /MP /DEXPLO_NATIVE_BUILD "/I$inc" @engine "/Fo$obj\" "/Fd$obj\vc.pdb" "/Fe$out\Explo.Native.dll" /LD `
    /link /DEBUG:FULL @ltcg /DLL "/IMPLIB:$out\Explo.Native.lib" "/PDB:$out\Explo.Native.pdb" advapi32.lib
if ($LASTEXITCODE -ne 0) { throw "DLL build failed ($LASTEXITCODE)" }

Write-Host '== native_smoke.exe'
& cl.exe @common @opt "/I$inc" (Join-Path $here 'tests\native_smoke.cpp') "/Fo$out\obj_test\" "/Fd$out\obj_test\vc.pdb" "/Fe$out\native_smoke.exe" `
    /link /DEBUG:FULL @ltcg "$out\Explo.Native.lib"
if ($LASTEXITCODE -ne 0) { throw "smoke test build failed ($LASTEXITCODE)" }

Write-Host '== walk_bench.exe'
& cl.exe @common @opt (Join-Path $here 'tests\walk_bench.cpp') "/Fo$out\obj_test\" "/Fd$out\obj_test\vc.pdb" "/Fe$out\walk_bench.exe" /link /DEBUG:FULL @ltcg
if ($LASTEXITCODE -ne 0) { throw "walk_bench build failed ($LASTEXITCODE)" }

Write-Host "Built: $out\Explo.Native.dll, $out\Explo.Native.lib, $out\native_smoke.exe"
