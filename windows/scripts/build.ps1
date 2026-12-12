<#
.SYNOPSIS
    Build libghostty and the Windows host.

.DESCRIPTION
    1. zig build the full libghostty DLL (x86_64-windows-gnu).
    2. dotnet build/publish the WinUI 3 host, which copies the DLL next to
       Ghostty.exe as libghostty.dll.

    zig and dotnet are looked up on PATH first, then in D:\dev\tools (where
    the local toolchain lives). Override with -Zig / -Dotnet.

.EXAMPLE
    .\windows\scripts\build.ps1
    .\windows\scripts\build.ps1 -Configuration Release -Publish
    .\windows\scripts\build.ps1 -SkipZig
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$SkipZig,
    [switch]$Publish,
    [string]$Zig,
    [string]$Dotnet
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$proj = Join-Path $repo 'windows\Ghostty\Ghostty.csproj'

function Find-Tool([string]$override, [string]$name, [string[]]$fallbacks) {
    if ($override) { return $override }
    $cmd = Get-Command $name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($f in $fallbacks) {
        $hit = Get-ChildItem -Path $f -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    throw "$name not found. Put it on PATH or pass -$($name -replace '\.exe$','')."
}

$zigExe = Find-Tool $Zig 'zig.exe' @('D:\dev\tools\zig-*\zig.exe')
$dotnetExe = Find-Tool $Dotnet 'dotnet.exe' @('D:\dev\tools\dotnet\dotnet.exe')

if (-not $SkipZig) {
    $optimize = if ($Configuration -eq 'Release') { 'ReleaseFast' } else { 'Debug' }
    Write-Host "==> zig build ($optimize) with $zigExe"
    Push-Location $repo
    try {
        & $zigExe build -Dapp-runtime=none -Dtarget=x86_64-windows-gnu "-Doptimize=$optimize"
        if ($LASTEXITCODE -ne 0) { throw "zig build failed ($LASTEXITCODE)" }
    } finally {
        Pop-Location
    }
}

$verb = if ($Publish) { 'publish' } else { 'build' }
Write-Host "==> dotnet $verb ($Configuration) with $dotnetExe"
& $dotnetExe $verb $proj -c $Configuration -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw "dotnet $verb failed ($LASTEXITCODE)" }

$out = Join-Path $repo "windows\Ghostty\bin\x64\$Configuration\net10.0-windows10.0.19041.0\win-x64"
if ($Publish) { $out = Join-Path $out 'publish' }
Write-Host "==> done: $out\Ghostty.exe"
