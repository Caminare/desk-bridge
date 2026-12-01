# H.264 video (T13)

Status: Draft (2026-12-01), implemented in the T13 pull request, not yet agreed or released. Closes issue #19 (proposal) and #5.

## Goal

Smooth motion (scrolling, dragging a window, a video playing) at a fraction of the bandwidth JPEG tiles need, without giving up sharp text when the screen is still. The agent encodes H.264 with the PC's hardware encoder when there is one (Media Foundation), the phone decodes it with WebCodecs. Capability-gated on all three sides: an old agent, an old relay or a browser without H.264 decoding keeps the JPEG tile stream as today.

## Choices made without measurements

The Roadmap row said the H.264 design would follow a timing log of where blur comes from. That log was not taken, so this build picks defaults and makes each one easy to change (agent environment):

1. **When to use H.264 (`DESKBRIDGE_VIDEO`)**: `auto` (default) streams JPEG tiles while the screen changes a little (typing, a blinking cursor) and switches to H.264 for motion: 3 changed frames within 1 s that each touch at least 4% of the tiles (`DESKBRIDGE_H264_MOTION_PCT`). When nothing has changed for 500 ms (`DESKBRIDGE_H264_SETTLE_MS`) it sends one sharp JPEG keyframe and goes back to tiles. `h264` uses H.264 for every frame (no settle frame), `jpeg` never.
2. **Bitrate**: about 0.08 bits per pixel at 30 frames per second, scaled by the relay's adaptive JPEG quality (62 is 1.0), between 300 kbit/s and `DESKBRIDGE_H264_MAX_KBPS` (default 8000). Constant bitrate, so a burst of motion never floods the link more than JPEG would.
3. **Encoder (`DESKBRIDGE_H264_ENCODER`)**: `auto` tries the hardware encoder first and falls back to Microsoft's software encoder if it is missing or fails; `hardware` or `software` forces one.
4. **Stream shape**: Constrained Baseline profile, no B-frames, low-latency mode, one frame in, one frame out, IDR only when needed (start of a burst, a keyframe request, a size or crop change).

The stats panel shows what a measurement needs: the codec of the latest frame and the encoder (`hw` or `sw`).

## Wire

1. **Capability**: a native agent with a working H.264 encoder (and `DESKBRIDGE_VIDEO` not `jpeg`) adds `h264: true` to `host:register`. The relay stores it as `HostProfile.h264`.
2. **Controller → relay**: `client:video { hostId, h264 }` after pairing with an `h264` host, `true` when the browser can decode H.264 (`VideoDecoder.isConfigSupported` for Constrained Baseline) and H.264 is not turned off in the stats panel. Only from a controller paired with that host. Sent again when the switch changes.
3. **Relay → agent**: `host:video { h264 }`, `true` only while every paired controller said `true`. Sent when that changes (a controller pairs, unpairs, disconnects or changes its answer) and again after the agent re-registers when `true`. A newly paired controller counts as `false` until it answers, so a JPEG keyframe always reaches it first.
4. **Frames**: a new frame version `0x04` (video frame), same envelope as v1 and v2 (`0x44`, version, uint16 header length, JSON header, payload). Header: `hostId?`, `seq`, `timestamp`, `w`, `h` (the coded size, even), `key` (an IDR), `codec` (`avc1.PPCCLL` from the stream's SPS), `region?` (as in `zoom-region.md`) and `stats?`. Payload: one H.264 access unit in Annex B byte stream format; an IDR access unit carries its SPS and PPS. Parsers reject a missing or malformed `codec`, `w`/`h` outside 2..16384 or odd, an empty payload, or an invalid `region`.
5. A `0x04` delta only makes sense after every earlier frame since the last IDR. The relay treats a skipped `0x04` delta like a skipped v2 delta (that controller waits for a keyframe, the agent is asked for one), and never caches `0x04` frames as the latest picture. Acks, the send window and keyframe requests work as for v2.
6. The direct connection (T15) carries `0x04` frames like any other binary message.

## Agent

1. Mixes video and JPEG frames in one stream, in order: a run of `0x04` frames always starts with an IDR, and the first JPEG frame after a run is a keyframe.
2. Never drops an encoded H.264 frame: during a run it encodes the next frame only once the sender has taken the previous one, never replaces a waiting frame, and forces an IDR if a frame was lost anyway (send failure, stale reference).
3. Converts the captured BGRA picture to NV12 (BT.601, limited range) and encodes the whole picture each time. A size or crop change creates a new encoder.
4. Media Foundation: the hardware encoder is an asynchronous MFT driven by its event queue; the software encoder is synchronous. Output is Annex B; parameter sets are cached and put in front of any IDR that lacks them.
5. A failing encoder is logged once and turned off until the agent restarts; the stream goes on with JPEG tiles.

## Controller

1. Decodes `0x04` frames with WebCodecs `VideoDecoder` (`optimizeForLatency`), one decoder per host, configured from the keyframe's `codec` and size, and draws each decoded picture over the whole canvas (or the zoom detail canvas, for a `region`). A frame is acked once drawn, as today.
2. A delta before any IDR, or after a decode error, is skipped and a keyframe is requested.
3. The stats panel shows the codec and has a switch to turn H.264 off for comparison (kept in this browser).

## Known limits

1. Untested on real hardware encoders in CI (the Windows runner has no GPU, and may lack Media Foundation, in which case the encoder tests skip). The software path is the tested one when Media Foundation is there.
2. One codec for all controllers of a host: one controller without H.264 keeps everyone on JPEG.
3. Frames still go over a reliable channel, so loss shows as delay rather than artefacts.
