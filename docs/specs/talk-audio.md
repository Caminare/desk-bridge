# Talk (A2)

Status: Draft (2026-12-01), implemented in the A2 pull request, not yet agreed or released. Terms: see `GLOSSARY.md` (Listen, Talk).

## Goal

Join a work meeting on the PC from the phone: the phone's microphone becomes a microphone on the PC. The agent plays what the phone sends into VB-CABLE (a free virtual audio cable the owner installs once), so meeting apps pick "CABLE Output" as their microphone. Headphones on the phone are assumed (no echo cancellation of the PC's audio beyond what the phone's browser does), no camera.

## Choices made without measurements

The Roadmap row said Talk's transport would follow A1's latency measurement on mobile data. That measurement was not taken, so this build picks defaults and makes each one easy to change:

1. **Transport**: the direct connection (T15) when it is open, otherwise the relay. Same packets on both.
2. **Agent jitter buffer**: starts playing once 60 ms is queued, trims back to 60 ms when more than 200 ms is queued. `DESKBRIDGE_TALK_TARGET_MS` and `DESKBRIDGE_TALK_MAX_MS` (agent environment) change them.
3. **Encoding**: Opus mono at 48 kHz, 20 ms packets, 32 kbps, application `voip`; `TALK_DEFAULTS` in `src/lib/talkConfig.ts`.
4. **Browser processing**: echo cancellation, noise suppression and automatic gain on (the browser's own), also in `TALK_DEFAULTS`.

The stats panel shows what a measurement needs: packets sent and dropped on the phone, and the path (Direct or Relay).

## Wire

1. **Capability**: a native agent that can play audio adds `talk: true` to `host:register`, and `talkDevice: true|false` for whether the VB-CABLE input (a render device whose name contains `CABLE Input`, or `DESKBRIDGE_TALK_DEVICE`) is present. When that changes (the cable is installed or removed while the agent runs), the agent sends `host:update { talkDevice }`. The relay stores both on `HostProfile`.
2. **Controller → relay**: `client:talk { hostId, on }`. Only an owner socket paired with that host, only for a host with `talk` and `talkDevice`. One talker per host: while another controller talks, the request is refused.
3. **Relay → controller**: `client:talk_state { hostId, on, reason? }` answers every `client:talk`, and is sent with `on: false, reason: 'unavailable'` when the relay ends Talk because the agent re-registered without the cable or reported it gone. `reason` is `busy` (another controller talks) or `unavailable` (no cable, no Talk support, or the agent is offline).
4. **Relay → agent**: `host:talk { on }` when the talker changes from none to one (`true`) or back (`false`), and again after the agent re-registers if a controller still talks (the talker survives an agent reconnect, like listeners). A talker that unpairs or disconnects stops talking.
5. **Controller → agent audio**: binary audio packets in the Listen format (version byte `0x03`, see `listen-audio.md`) with `ch: 1`. Through the relay, the header carries `hostId`; the relay forwards a packet only from that host's talker, strips nothing, and drops it when the agent's socket has more than 256 KiB waiting. On an open direct connection the controller sends the same packet as a binary message (`kind` 1) and the agent accepts it only while Talk is on.

## Agent

1. While `host:talk` is on, opens the VB-CABLE input with WASAPI in shared mode and keeps it playing: decoded speech when there is some, silence otherwise. Closes it on `off`, relay disconnect, pause and exit.
2. Decodes each packet with Opus (Concentus, mono, 48 kHz). A gap of up to 3 packets is filled with packet loss concealment; a longer gap resets the decoder.
3. Jitter buffer: holds decoded samples; playback waits until the target is queued, plays through, and goes back to waiting after an underrun. More than the maximum queued drops the oldest samples down to the target.
4. Resamples to the device's mix rate and copies the mono signal to every channel.
5. Packets that arrive while Talk is off, from a disconnected relay, or that do not parse are dropped.

## Controller

1. Talk toggle next to Listen, shown for hosts with `talk`. Greyed out with "Install VB-CABLE on the PC" and a link to https://vb-audio.com/Cable/ when `talkDevice` is false, and with a short reason when the browser lacks `getUserMedia`, `AudioEncoder` or Opus encoding.
2. Turning Talk on (inside the tap) asks for the microphone, turns Listen on too, and sends `client:talk on`. Turning it off releases the microphone and sends `off`; Listen stays as it is.
3. Captures with an `AudioWorklet` on a 48 kHz `AudioContext`, encodes with WebCodecs `AudioEncoder`, and sends each packet on the direct connection when open, otherwise on the relay socket. A packet is dropped instead of sent when the relay socket has more than 64 KiB waiting.
4. Foreground only, like Listen: hidden turns Talk off.
5. Voice dictation in the keyboard drawer is disabled while Talk is on (both use the microphone).

## Out of scope

1. Installing VB-CABLE for the owner (the agent only detects it), setting it as the default microphone, or muting the PC's speakers.
2. Echo cancellation of the PC's audio when the phone plays Listen on its loudspeaker.
3. A camera.

## Done when

The Roadmap row A2: from the phone, join a meeting on the PC and be heard, with the cable detected and Talk greyed out without it, and dictation disabled while talking.
