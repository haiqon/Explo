# Explo, MIT License. See LICENSE.
# Builds the native engine (Windows, needs Visual Studio C++ tools), then the .NET solution, then runs the tests.
#   powershell -File scripts\build.ps1 [-Configuration Release] [-SkipNative] [-SkipTests]
param(
    [string]$Configuration = "Debug",
    [switch]$SkipNative,
    [switch]$SkipTests
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

if (-not $SkipNative -and $IsWindows -ne $false) {
    & powershell -ExecutionPolicy Bypass -File (Join-Path $root "native\build.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Native build failed" }
}

dotnet build (Join-Path $root "Explo.sln") -c $Configuration -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

if (-not $SkipTests) {
    dotnet test (Join-Path $root "tests\Explo.Tests\Explo.Tests.csproj") -c $Configuration -nologo --no-build
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
}
