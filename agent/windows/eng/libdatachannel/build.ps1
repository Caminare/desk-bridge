<#
.SYNOPSIS
  Builds datachannel.dll (libdatachannel, data channels only) for the vendored copy in third_party/libdatachannel/.

.DESCRIPTION
  Runs in the "Build libdatachannel" workflow on a GitHub windows runner; builds and CI of the agent do not run it.
  Use it only to upgrade libdatachannel: run the workflow, download its artifact, copy the files into
  third_party/libdatachannel/, update the version table in its README.md, and commit.

  Uses the runner's vcpkg with the x64-windows-deskbridge triplet (static dependencies and CRT, one dynamic
  datachannel.dll) and libdatachannel's [core] feature (no media transport, no WebSocket). Writes the DLL, its
  SHA-256 (checked by CI), rtc.h, every port's license and BUILDINFO.txt (vcpkg commit, port versions, the DLL's
  imports and the C layout of rtcConfiguration) to -OutDir.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutDir
)

$ErrorActionPreference = 'Stop'
$triplet = 'x64-windows-deskbridge'
$vcpkgRoot = $env:VCPKG_INSTALLATION_ROOT
if (-not $vcpkgRoot) { throw 'VCPKG_INSTALLATION_ROOT is not set (expected on GitHub windows runners).' }
$vcpkg = Join-Path $vcpkgRoot 'vcpkg.exe'

& $vcpkg install "libdatachannel[core]:$triplet" --overlay-triplets="$PSScriptRoot\triplets" --clean-after-build
if ($LASTEXITCODE -ne 0) { throw "vcpkg install failed ($LASTEXITCODE)." }

$installed = Join-Path $vcpkgRoot "installed\$triplet"
New-Item -ItemType Directory -Force -Path $OutDir, (Join-Path $OutDir 'licenses') | Out-Null
$dll = Join-Path $installed 'bin\datachannel.dll'
if (-not (Test-Path $dll)) { throw "datachannel.dll is not in $installed\bin." }
Copy-Item $dll $OutDir
Copy-Item (Join-Path $installed 'include\rtc\rtc.h') $OutDir
Get-ChildItem (Join-Path $installed 'share') -Directory | ForEach-Object {
    $copyright = Join-Path $_.FullName 'copyright'
    if (Test-Path $copyright) { Copy-Item $copyright (Join-Path $OutDir "licenses\$($_.Name).txt") }
}

$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$work = Join-Path ([IO.Path]::GetTempPath()) ('ldc-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Push-Location $work
try {
    # A field missing from this libdatachannel version fails the compile: record it instead of failing the build.
    cmd /c "`"$vcvars`" >nul && cl /nologo /I`"$installed\include`" `"$PSScriptRoot\layout.c`" /Fe:layout.exe > cl.txt 2>&1 && layout.exe > layout.txt"
    $layout = if ($LASTEXITCODE -eq 0) { Get-Content layout.txt -Raw } else { "Layout check failed:`n" + (Get-Content cl.txt -Raw) }
    cmd /c "`"$vcvars`" >nul && dumpbin /nologo /dependents `"$dll`" > deps.txt"
    if ($LASTEXITCODE -ne 0) { throw "dumpbin failed ($LASTEXITCODE)." }
    $deps = Get-Content deps.txt -Raw
    Write-Host $layout
    Write-Host $deps
}
finally {
    Pop-Location
}

$hash = (Get-FileHash (Join-Path $OutDir 'datachannel.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path (Join-Path $OutDir 'datachannel.dll.sha256') -Value "$hash  datachannel.dll" -NoNewline -Encoding ascii

$commit = (& git -C $vcpkgRoot rev-parse HEAD).Trim()
$list = (& $vcpkg list --x-full-desc | Out-String).Trim()
@"
vcpkg commit: $commit
triplet: $triplet
datachannel.dll SHA-256: $hash

Installed ports:
$list

rtcConfiguration layout:
$layout
DLL imports:
$deps
"@ | Set-Content -Path (Join-Path $OutDir 'BUILDINFO.txt') -Encoding utf8
Write-Host "datachannel.dll $hash"
