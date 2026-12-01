# Zoom-aware region streaming (T12)

Status: Draft (2026-12-01), implemented in the T12 pull request, not yet agreed or released.

## Goal

When you zoom in on the phone, spend the stream's pixel budget on the part of the screen you are looking at, so zoomed text is sharp instead of an upscaled blur. Works with the JPEG tile stream today; H.264 (T13) uses the same wire messages when it lands. Capability-gated: an old agent or relay keeps streaming the whole monitor.

## Wire

1. **Capability**: the native agent adds `region: true` to `host:register`. The relay stores it as `HostProfile.region`; controllers only ask for a region from such hosts.
2. **Controller → relay**: `client:region { hostId, rect: [x, y, w, h] | null }`, normalized to the active monitor (0..1, `w`/`h` > 0, `x + w` ≤ 1, `y + h` ≤ 1; values a little outside are clamped). Only a controller paired with that host is accepted (same check as `client:keyframe_request`). `null` means the whole screen.
3. **Relay → agent**: `host:region { rect: [x, y, w, h] | null }`, the effective region: `null` unless every paired controller has asked for a region, otherwise the bounding box of their regions. Sent when it changes (a controller asks, unpairs or disconnects), and again after the agent re-registers when it is not `null`.
4. **Frames**: every v2 frame (keyframe and delta) of a cropped stream carries `region: [x, y, w, h, sw, sh]` in its header, integers in the monitor's physical pixels, where `sw` × `sh` is the monitor size. The frame's `w` × `h` is the stream size of the crop; tiles are in stream pixels of the crop. Parsers reject a `region` that is not six integers with `sw`, `sh` in 1..16384, `x`, `y` ≥ 0, `w`, `h` ≥ 1, `x + w` ≤ `sw` and `y + h` ≤ `sh`. A frame without `region` shows the whole monitor, as today.

## Agent

1. Keeps the latest `host:region`; forgets it on disconnect (the relay sends it again).
2. Per capture: converts the normalized rect to monitor pixels (rounded outward, at least 64 px each way). It streams the whole monitor instead when the crop covers 80% or more of the monitor's area, or when the whole monitor already fits the pixel budget unscaled (cropping would not add detail).
3. The crop's stream size comes from the same pixel budget (`StreamSizer`) and never exceeds the crop's own size, so a cropped stream costs about the same bandwidth as the whole screen.
4. A crop change resets the diff reference, so the next frame is a keyframe. DXGI crops on the GPU (video processor source rect); GDI crops in `StretchBlt`. Dirty rects and a cursor drawn into frames are mapped into the crop. `host:cursor` positions stay in monitor pixels.

## Relay

1. Keeps each controller's requested region per host and computes the effective region as above; forwards it only to agents with `region`.
2. Never caches a cropped keyframe as the host's thumbnail or the first picture for a newly paired controller.

## Controller

1. While zoomed past 1× on a host with `region`, it asks for the visible part of the picture plus a 15% margin on each side (clamped to the screen). It asks for `null` when that would cover 80% or more of the screen, when zoom returns to 1×, and for the old host when you switch hosts or leave the deck.
2. Hysteresis: it keeps the current region while the visible part stays inside it and the region is not more than 1.5× the area it would ask for now; requests are debounced (150 ms) so a pinch or pan sends one message when it settles.
3. The compositor keeps the whole-monitor picture (last full frame) and a detail canvas for the region. Region frames are drawn into the detail canvas and also, scaled down, into the whole-monitor picture, so the minimap, thumbnails and panning backdrop stay current where you look. The detail canvas is shown over the picture at the region's position, inside the zoomed view. A full (uncropped) keyframe hides it.
4. If the first frame a controller gets is cropped (another controller is zoomed), it starts the whole-monitor picture black at the monitor's aspect ratio and fills in what the region frames show.
5. Stats show the zoom detail gain while a region is streamed.

## Known limits

1. Outside the region the picture is only as fresh as the last full frame or region frame that covered it. Panning past the margin shows that older picture for a moment until the new region's keyframe arrives.
2. With two controllers zoomed into different places, the region is their bounding box, so the gain is smaller.

## Out of scope

1. H.264 (T13). Its encoder will crop the same way.
2. 4:4:4 refinement tiles (dropped, superseded by T13).

## Done when

The Roadmap row T12: the zoomed region is streamed at higher detail on whichever encoder is active, capability-gated.
