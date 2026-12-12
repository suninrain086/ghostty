<#
.SYNOPSIS
    Set the main-thread stack reserve of a PE32+ executable (like
    editbin /STACK), so no MSVC tools are needed.

.DESCRIPTION
    libghostty, especially Debug builds, uses far more stack than the 1 MiB
    the .NET apphost reserves for the main thread, and ghostty_init
    overflows it. Executables Zig links get 16 MiB by default, so that is
    what we use for Ghostty.exe too. Runs as a post-build step.
#>
param(
    [Parameter(Mandatory)] [string]$Path,
    [uint64]$Reserve = 16MB
)

$ErrorActionPreference = 'Stop'
$bytes = [System.IO.File]::ReadAllBytes($Path)
$pe = [BitConverter]::ToInt32($bytes, 0x3C)
if ([BitConverter]::ToUInt32($bytes, $pe) -ne 0x00004550) { throw "$Path is not a PE file" }

$opt = $pe + 24
if ([BitConverter]::ToUInt16($bytes, $opt) -ne 0x20B) { throw "$Path is not PE32+" }

# PE32+ optional header: SizeOfStackReserve at +72 (8 bytes).
$current = [BitConverter]::ToUInt64($bytes, $opt + 72)
if ($current -eq $Reserve) { return }
[BitConverter]::GetBytes($Reserve).CopyTo($bytes, $opt + 72)
[System.IO.File]::WriteAllBytes($Path, $bytes)
Write-Host "set-stack-size: $Path stack reserve $current -> $Reserve"
