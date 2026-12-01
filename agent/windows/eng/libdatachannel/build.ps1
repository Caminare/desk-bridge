<#
.SYNOPSIS
  Builds datachannel.dll (libdatachannel, data channels only) into agent/windows/third_party/libdatachannel/.

.DESCRIPTION
  Run by the agent's Windows CI job through .github/actions/libdatachannel, which caches the result; the DLL is not
  committed. Locally (Windows, Visual Studio with C++, vcpkg) run it with -OutDir pointing at the same folder; without
  the DLL the agent still builds and runs, it just does not offer direct connections. See README.md here.

  Uses vcpkg (VCPKG_INSTALLATION_ROOT or VCPKG_ROOT) with the x64-windows-deskbridge triplet (static dependencies and
  CRT, one dynamic datachannel.dll) and libdatachannel's [core] feature (no media transport, no WebSocket). Fails
  when the C layout of rtcConfiguration differs from layout.expected.txt (which LibDataChannelNative mirrors) or when
  the DLL imports anything but Windows system DLLs. Writes the DLL, its SHA-256, rtc.h, every port's license and
  BUILDINFO.txt (vcpkg commit, port versions, layout, imports) to -OutDir.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutDir
)

$ErrorActionPreference = 'Stop'
$triplet = 'x64-windows-deskbridge'
$vcpkgRoot = if ($env:VCPKG_INSTALLATION_ROOT) { $env:VCPKG_INSTALLATION_ROOT } else { $env:VCPKG_ROOT }
if (-not $vcpkgRoot) { throw 'Set VCPKG_INSTALLATION_ROOT or VCPKG_ROOT to a vcpkg checkout (GitHub windows runners set the first).' }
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
    cmd /c "`"$vcvars`" >nul && cl /nologo /I`"$installed\include`" `"$PSScriptRoot\layout.c`" /Fe:layout.exe > cl.txt 2>&1 && layout.exe > layout.txt"
    if ($LASTEXITCODE -ne 0) { throw "Layout check did not compile (a field was renamed or removed?):`n$(Get-Content cl.txt -Raw)" }
    $layout = Get-Content layout.txt -Raw
    Write-Host $layout
    $normalize = { param($text) (($text -split "`r?`n") | ForEach-Object { ($_ -replace '\s+', ' ').Trim() } | Where-Object { $_ }) -join "`n" }
    if ((& $normalize $layout) -ne (& $normalize (Get-Content (Join-Path $PSScriptRoot 'layout.expected.txt') -Raw))) {
        throw 'rtcConfiguration layout differs from layout.expected.txt: update LibDataChannelNative.RtcConfiguration, its test and that file together.'
    }

    cmd /c "`"$vcvars`" >nul && dumpbin /nologo /dependents `"$dll`" > deps.txt"
    if ($LASTEXITCODE -ne 0) { throw "dumpbin failed ($LASTEXITCODE)." }
    $deps = Get-Content deps.txt -Raw
    Write-Host $deps
    # One self-contained file: anything beyond Windows system DLLs (a CRT, a dynamic OpenSSL) would be missing on users' PCs.
    $allowed = 'KERNEL32.dll', 'USER32.dll', 'ADVAPI32.dll', 'WS2_32.dll', 'IPHLPAPI.DLL', 'CRYPT32.dll', 'bcrypt.dll'
    $imports = [regex]::Matches($deps, '(?m)^\s+(\S+\.dll)\s*$', 'IgnoreCase') | ForEach-Object { $_.Groups[1].Value }
    if (-not $imports) { throw 'Could not read the DLL imports.' }
    $unexpected = $imports | Where-Object { $name = $_; -not ($allowed | Where-Object { $_ -ieq $name }) }
    if ($unexpected) { throw "datachannel.dll imports unexpected DLLs: $($unexpected -join ', ')" }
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
