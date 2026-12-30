# Builds LoadView.exe using the in-box .NET Framework C# compiler (no SDK required).
# Produces a single native exe under .\bin that runs on any Windows 10/11 machine.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc" }

$bin = Join-Path $root 'bin'
if (-not (Test-Path $bin)) { New-Item -ItemType Directory -Path $bin | Out-Null }

# Windows' own data usage figures (the DATA section) and AirPods' battery (AppleBattery: Windows' Bluetooth
# LE advertisement watcher) come through WinRT, which the .NET Framework compiler reaches with two facades
# from the framework folder and the Windows metadata of the namespaces used. All of them are part of
# Windows 10 and 11 themselves (and of the GitHub runner). Without System32\WinMetadata (a Server Core
# image), the Windows SDK's union metadata stands in.
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$winmd = Join-Path $env:WINDIR 'System32\WinMetadata'
$winrt = @((Join-Path $fw 'System.Runtime.dll'), (Join-Path $fw 'System.Runtime.InteropServices.WindowsRuntime.dll'))
# One entry per WinRT namespace used: Windows.Foundation for any WinRT call at all, Windows.Networking for
# the data usage figures, Windows.Devices for the Bluetooth watcher and Windows.Storage for its buffers.
$meta = @('Windows.Foundation.winmd', 'Windows.Networking.winmd', 'Windows.Devices.winmd', 'Windows.Storage.winmd') |
        ForEach-Object { Join-Path $winmd $_ }
if (@($meta | Where-Object { -not (Test-Path $_) }).Count -gt 0) {
    # The version folders only (10.0.x): UnionMetadata\Facade holds a different, smaller Windows.winmd.
    $union = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\*\Windows.winmd" -ErrorAction SilentlyContinue |
             Where-Object { $_.Directory.Name -match '^\d' } | Sort-Object FullName | Select-Object -Last 1
    if ($union) { $meta = @($union.FullName) }
}
$winrt += $meta
foreach ($r in $winrt) { if (-not (Test-Path $r)) { throw "Reference not found: $r" } }

$out      = Join-Path $bin 'LoadView.exe'
$manifest = Join-Path $root 'app.manifest'
$icon     = Join-Path $root 'LoadView.ico'
$sources  = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }

$cscArgs = @(
    '/nologo'
    '/target:winexe'
    '/platform:x64'        # deterministic PDH struct layout
    '/optimize+'
    '/codepage:65001'      # read sources as UTF-8
    "/out:$out"
    "/win32manifest:$manifest"
    '/r:System.dll'
    '/r:System.Drawing.dll'
    '/r:System.Windows.Forms.dll'
    '/r:System.Management.dll'
    '/r:System.IO.Compression.dll'          # unzip the optional temp-driver download
    '/r:System.IO.Compression.FileSystem.dll'
    '/r:System.Web.Extensions.dll'          # JSON reader for the new-version check (in-box, part of .NET 4.x)
)
$cscArgs += $winrt | ForEach-Object { "/r:$_" }   # WinRT: the DATA section and AirPods (see above)
if (Test-Path $icon) { $cscArgs += "/win32icon:$icon" }
$cscArgs += $sources

Write-Host "Compiling $($sources.Count) source file(s)..."
& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE)" }

Write-Host "Built $out"
