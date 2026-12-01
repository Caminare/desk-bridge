# libdatachannel (datachannel.dll)

The agent's direct connection (T15, `docs/specs/direct-connection.md`) uses
[libdatachannel](https://github.com/paullouisageneau/libdatachannel)'s C API for one WebRTC data channel.
`build.ps1` builds it with vcpkg into `agent/windows/third_party/libdatachannel/` (git-ignored):

- `datachannel.dll`: libdatachannel `[core]` (data channels only, no media or WebSocket), with libjuice (ICE),
  usrsctp (SCTP), OpenSSL (DTLS) and plog linked in statically, and the static C runtime. It needs only Windows
  system DLLs; the script fails otherwise.
- `rtc.h`, `licenses/<port>.txt`, `datachannel.dll.sha256` and `BUILDINFO.txt` (vcpkg commit, port versions,
  struct layout, imports).

## Where it is built

CI builds it in the agent's Windows job through `.github/actions/libdatachannel`, cached by a hash of this
folder, so it rebuilds only when something here changes. The release zip bundles it into `DeskBridge.Agent.exe`,
and `eng/package-release.ps1` refuses to pack without it.

Locally it is optional: without the DLL the agent builds, runs and streams through the relay, and simply does not
offer direct connections. To build it on Windows you need Visual Studio with the C++ workload and a vcpkg
checkout (`VCPKG_ROOT`):

```powershell
./agent/windows/eng/libdatachannel/build.ps1 -OutDir agent/windows/third_party/libdatachannel
```

## Why built, not vendored or from NuGet

The NuGet options were a WebRTC stack whose license restricts use (SIPSorcery) and a wrapper shipping prebuilt
DLLs of unknown provenance with a single maintainer. libdatachannel is widely used and permissively licensed
(MPL-2.0), and building it in our own CI from vcpkg's recipes keeps the binary traceable to its sources.

## Updating

Bump the number in `REVISION`. The next CI run rebuilds with the runner's current vcpkg ports; check the versions
it prints (BUILDINFO) in the job log. If `rtc.h` changed `rtcConfiguration`, the build fails on purpose: update
`layout.expected.txt`, `LibDataChannelNative.RtcConfiguration` and `LibDataChannelNativeTests` together.
