# macOS host (P2)

Status: Draft (2026-12-01), implemented in the P2 pull request, not yet agreed or released. Not tried on a real Mac yet: CI is the first compile of the Swift shim and the agent.

## Goal

Control a Mac from the phone the same way as a Windows PC: see the screen, move and click, scroll, type text, press keys and shortcuts, pick a display. The relay and the controller treat a Mac as one more native agent; nothing changes for Windows hosts.

## Out of scope for this build

- **Signing and notarization (T14)**: skipped (parked: it needs a paid Apple Developer ID). The build is unsigned (the dylib is ad-hoc signed) and a self-contained .NET app is many binaries, so Gatekeeper would stop each one; the first-run steps clear the download's quarantine mark instead (`xattr -dr com.apple.quarantine ~/DeskBridge`). macOS may ask again for Screen Recording and Accessibility after every update, because the permission is tied to the binary.
- Listen and Talk (audio), the direct connection (T15), H.264 (T13), a separately drawn cursor, dirty rectangles and 4:4:4 JPEG. The agent never advertises them, so the relay and the controller fall back exactly as for an older Windows agent.
- A menu bar app. The agent is a command-line program: enroll in Terminal, then let it start at login.

## Wire

1. `host:register` carries `agentType`: the Windows agent now sends `"windows-native"` and the Mac agent `"macos-native"`. The relay keeps only the known values (`windows-native`, `macos-native`, `browser-host`, `virtual-sandbox`, `sanitizeAgentType`); anything else or missing is `browser-host`, as before. A Mac host with no `activeWindow` reads "macOS Desktop".
2. `cursor` in `host:register` is now optional for native agents: the Mac agent leaves it out, so it never gets `clientCursor` and keeps the cursor in the frames (ScreenCaptureKit draws it).
3. No other message changes. Input arrives as the same `client:input` events; the Mac agent maps them as below.

## Agent (`agent/macos/`)

1. **Projects**: `DeskBridge.Agent.Mac` (library: capture, encoding, input, host settings) and `DeskBridge.Agent.Mac.App` (the `DeskBridge.Agent` executable), both `net10.0`, reusing `DeskBridge.Agent.Core` from `agent/windows/` for the protocol, tiling, pacing, enrollment, supervisor and input parsing. The platform-neutral input pieces (`IInputInjector`, `InputCoalescer`, `InputWorker`) moved into Core for this.
2. **Native shim** (`native/DeskBridgeMac.swift`, built by `native/build.sh` into a universal `libdeskbridge_mac.dylib`): ScreenCaptureKit capture of one display (BGRA, sRGB, scaled to the requested size, optional source rectangle for zoom), ImageIO JPEG encoding, the IOKit power assertion and the permission checks. Everything else (display list, input) is P/Invoke into Core Graphics. Needs macOS 13 or later.
3. **Capture**: one `SCStream` per display and size, restarted when the size, crop or display changes. Only complete frames count; a frame is copied into a managed buffer, cropped or padded to the requested size while a new setup takes effect. No dirty rectangles, so `TileDiffer` finds the changed tiles. A lost stream (display unplugged, permission taken away) is logged and restarted on the next capture.
4. **Displays**: listed with `CGGetActiveDisplayList`, in pixels from the display mode, with the main display as primary. Positions are in points, so the controller's monitor picker shows them in the right order.
5. **Input**: Core Graphics events posted to the HID event tap.
   - Pointer: normalized positions map to the display in global points; relative moves are pixels divided by the display's scale, kept on the display. Moves while a button is held are drags. Double-click sets the click state to 2.
   - Scroll: 3 lines per wheel notch (the Windows default), fractions kept between events.
   - Text: Unicode key events, at most 20 UTF-16 units each, never splitting a surrogate pair; newline is Return, tab is Tab.
   - Keys: by position (DOM `code` → Mac virtual key, as Chromium maps them), so Mac shortcuts work from any controller keyboard. Every event carries the flags of the modifiers held at that moment, with the left/right device bits; modifier keys post as flags-changed events. Keys a Mac lacks (PrintScreen, ScrollLock, Pause, F21–F24, browser and most media keys, the JIS conversion keys) are ignored and logged once each.
   - Chords: resolved against a US ANSI layout. Win is Command, so the controller's shortcuts (Cmd+C, Cmd+Tab) mean the Mac ones. The controller's lock (Win+L) is typed as Cmd+L, and its Task Manager key (Ctrl+Shift+Esc) opens Force Quit (Cmd+Option+Esc).
   - Released on stop: every key and button still held is released when the controller goes away.
6. **Host settings**:
   - State in `~/Library/Application Support/DeskBridge/` (`agent.json` as on Windows, `host-secret` as a file only the user can read, mode 0600). Not the Keychain, because an unsigned build would ask for the Keychain password after every update.
   - Log in `~/Library/Logs/DeskBridge/agent.log` (1 MB, rolled) and the terminal.
   - Start at login: `--autostart on|off` writes or removes `~/Library/LaunchAgents/com.deskbridge.agent.plist` (RunAtLoad, restarted if it exits with an error, GUI sessions only). Takes effect at the next login.
   - Keep awake: `--keep-awake on|off`, as on Windows, holds an assertion that keeps the display from sleeping and reports user activity every 50 s.
   - One agent per user (a lock file in the state folder).
7. **Permissions**: at start the agent checks Screen Recording and Accessibility, asks macOS to show the prompts when missing, and logs what it has. Without Screen Recording the stream is black or empty; without Accessibility input is ignored. Both are granted to the agent's executable (or Terminal, when started from it).
8. **Enrollment**: `DeskBridge.Agent --enroll <link>` (with `--name`), or run without arguments in Terminal and paste the enrollment link when asked. `--reenroll` starts over. Non-interactive starts with no enrollment exit quietly.

## Controller

1. `hostPlatform(agentType)` (`src/lib/hostPlatform.ts`) holds what differs for a Mac host: the shortcut buttons (Cmd+Tab, Copy, Paste, Undo, Spotlight, Mission Control, Close, Force Quit), the modifier labels (Control, Option, Shift, Cmd) and the host's name in hints.
2. Win+L doesn't lock a Mac (it is Cmd+L), so for a Mac host the Lock PC button is hidden and neither the button's warning nor the physical keyboard's Win+L handling applies (`locksOnWinL`).
3. Everything else (zoom, monitor picker, quality) works unchanged; Listen, Talk, direct and H.264 stay hidden because the host doesn't advertise them.

## Release (R3)

1. Pushing an `agent-vX.Y.Z` tag runs `.github/workflows/agent-release.yml`: it calls `agent-windows.yml` and `agent-macos.yml` and, when both pass, publishes one GitHub release with `deskbridge-agent-win-x64.zip`, `deskbridge-agent-macos-arm64.zip` and `deskbridge-agent-macos-x64.zip`. Same tag and version for both platforms; no release appears if either fails.
2. `agent/macos/eng/package-release.sh <version> <rid>` publishes self-contained, sets the version from the tag and packs one `DeskBridge` folder (agent, shim, `Read me first.txt`, `THIRD-PARTY-NOTICES.txt`, `licenses/`) with `ditto`, so executable bits survive and Finder unzips to a `DeskBridge` folder. CI unpacks the arm64 zip the same way and checks `--version`.
3. The Host tab's Mac card links to `releases/latest/download/` for both zips and shows the first-run steps: move the folder to the home folder, `xattr -dr com.apple.quarantine ~/DeskBridge`, run `~/DeskBridge/DeskBridge.Agent`, paste the Add a PC link, allow Screen Recording and Accessibility, `--autostart on`.
4. Releases before the first one with Mac zips (agent-v0.3.0 and older) have none, so the Mac links 404 until the next tag.

## Known limitations

- Chords use the US ANSI positions: on an AZERTY or QWERTZ Mac some letter shortcuts (Cmd+Z on QWERTZ, Cmd+A/Q/W/M on AZERTY) land on the US key. Typed text is not affected (it goes as Unicode).
- ImageIO has no chroma subsampling control; tiles are whatever ImageIO picks for the quality.
- The cursor is in the frames, so it moves at the frame rate.
- Untested on Intel Macs and on macOS 13 beyond the build.
