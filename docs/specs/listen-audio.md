# Listen (A1)

Status: Draft (2026-12-01), implemented in the A1 pull request, not yet agreed or released. Terms: see `GLOSSARY.md` (Listen, Talk).

## Goal

Hear the host's default output device on the controller: a Listen toggle in the Control Deck, off by default and per controller, playing on Android Chrome and iOS Safari while the app is in the foreground. No lip-sync with the picture. The measured latency on mobile data decides Talk's (A2) transport.

## Wire

1. **Capability**: a native agent that can capture audio adds `audio: true` to `host:register`. The relay stores it as `HostProfile.audio` and controllers show the Listen toggle only for such hosts.
2. **Controller → relay**: `client:listen { hostId, on: boolean }`. Only an owner socket paired with that host may listen (same check as `client:keyframe_request`). The relay keeps `entry.listeners`, a subset of `entry.controllers`.
3. **Relay → agent**: `host:listen { on: boolean }` when the listener count goes 0 → 1 (`on: true`) or 1 → 0 (`on: false`), and again after the agent re-registers if listeners remain. A controller that unpairs or disconnects stops listening.
4. **Agent → relay → controller**: binary audio packets, version byte `0x03`, same envelope as frames:

   ```
   byte 0     0x44 ('D')
   byte 1     0x03 (audio packet)
   bytes 2-3  big-endian uint16 header length N
   bytes 4..  N bytes of UTF-8 JSON header: { hostId?, seq, sr: 48000, ch: 2, dur: 20 }
   rest       one Opus packet (non-empty)
   ```

   `seq` is a uint32 packet counter that wraps and counts only packets actually sent (silence does not advance it); a gap means lost or dropped packets. `dur` is the packet duration in ms. The relay forwards a packet only to listeners (rewriting `hostId` like frames), drops it for a listener whose `bufferedAmount` is at or above the frame backlog limit, never caches it and never acks it. Audio does not count toward the agent's send window.

## Agent

1. WASAPI loopback on the default render device while `host:listen` is on; stops on `on: false`, relay disconnect, pause and exit. Follows default-device changes by restarting capture.
2. Converts to 48 kHz stereo float (resample when the mix rate differs, downmix or duplicate channels), cuts 20 ms frames (960 samples per channel), encodes Opus at about 64 kbps (application `audio`), and sends each packet as one `0x03` message.
3. Silence: when the loopback delivers nothing (nothing is playing), nothing is sent. The controller treats a gap as silence.
4. Audio sends never block or delay frames: packets go out on the existing socket through the relay client's send serialisation, and a packet that would wait behind a send is dropped rather than queued for more than about 100 ms.

## Controller

1. Listen toggle in the Control Deck, shown for hosts with `audio`, off by default, not persisted. Turning it on creates or resumes an `AudioContext` inside the tap (required on iOS) and sends `client:listen on`.
2. Decodes with WebCodecs `AudioDecoder` (`opus`, 48 kHz, 2 channels). Where `AudioDecoder` or the config is unsupported, the toggle is disabled with a short reason.
3. Jitter buffer: schedules decoded audio on the `AudioContext` timeline with a target of 80 ms; if more than 300 ms is queued it drops packets until back at the target; after a gap (silence or loss) it restarts at the target.
4. Foreground only: when the page is hidden, it sends `client:listen off` and suspends the context; when visible again with the toggle on, it resumes and sends `on`. Switching hosts or leaving the deck turns Listen off for the old host.
5. Stats panel shows queued audio ms, late/dropped packets and an estimate of latency (half the frame RTT plus queued audio) for the A2 transport decision.

## Out of scope

1. Muting the PC's speakers while listening (needs a check on a real PC that loopback stays audible).
2. Talk (A2), lip-sync, background playback, the browser host demo mode.

## Done when

The Roadmap row A1: the toggle plays the host's output on Android Chrome and iOS Safari, off by default, per controller, foreground only, and latency on mobile data is measured.
