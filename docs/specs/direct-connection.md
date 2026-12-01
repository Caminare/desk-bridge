# Direct connection (T15)

Status: Draft (2026-12-01), implemented in the T15 pull request, not yet agreed or released.

## Goal

Carry the hot path (frames, Listen audio, cursor, acks, keyframe requests and input) straight between the phone and the PC over a WebRTC data channel when they can reach each other, so a click and its result skip the relay's two extra hops. The relay still authenticates both sides, carries the signalling and everything else, and stays the automatic fallback. Capability-gated: an old agent, an old relay or a browser without WebRTC keeps using the relay as today.

## Wire

### Capability and ICE servers

1. The native agent adds `direct: true` to `host:register` when its WebRTC library loaded. The relay stores it as `HostProfile.direct`; controllers only offer a direct connection to such hosts.
2. `DESKBRIDGE_ICE_SERVERS` (relay env, optional) is a JSON array of `{ urls, username?, credential? }` (strings, `stun:`/`turn:`/`turns:` URLs, at most 8 servers). Invalid values are ignored with a warning. The relay sends the list as `iceServers` in `host:registered` (agents with `direct`) and in `client:paired` (hosts with `direct`). The default is an empty list: host candidates only, so a direct connection works on the same network. Add a STUN server (and a TURN server for symmetric NATs) to try it across networks.

### Signalling (over the existing relay WebSocket)

1. **Controller → relay**: `client:rtc { hostId, id, kind, sdp?, candidate?, mid? }`. `id` is the controller's connection attempt id (1–64 of `A–Z a–z 0–9 _ -`). `kind` is `offer` (with `sdp`), `candidate` (with `candidate`, `mid`; an empty `candidate` means end of candidates) or `close`. Accepted only from a controller paired with that host, and only for hosts with `direct`.
2. **Relay → agent**: `host:rtc { from, id, kind, sdp?, candidate?, mid? }`. `from` is an opaque id the relay gives each controller socket; the agent echoes it as `to`.
3. **Agent → relay**: `host:rtc { to, id, kind, sdp?, candidate?, mid? }` with `kind` `answer` (with `sdp`), `candidate` or `close`. Accepted only from the socket that registered the host, and forwarded only to that host's paired controller with that id.
4. **Relay → controller**: `client:rtc { hostId, id, kind, sdp?, candidate?, mid? }`.
5. Limits: `sdp` at most 20,000 characters, `candidate` at most 1,024, `mid` at most 64. Anything else is dropped.
6. **Agent → relay**: `host:direct { on }` when the data channel opens (`true`) or closes (`false`). While `on`, the relay skips its keyframe timing and quality probing for that host (it sees no frames) and resets the adaptive level to the user's cap. When it goes `false`, the relay marks every controller as needing a keyframe and asks the agent for one. A re-register clears it.

### Data channel

1. The controller creates the offer and one data channel labelled `deskbridge`, reliable and ordered; the agent answers. DTLS fingerprints travel in the SDP over the authenticated relay connection, so only the controller that the relay paired can complete the handshake. The agent opens no listening port: libjuice binds UDP sockets for ICE only, which accept only STUN with this session's ICE credentials and DTLS with the signalled fingerprint.
2. Messages are chunked so no SCTP message exceeds 16 KiB (the interoperable size). Each data channel message is one binary message: byte 0 is `kind | 0x80 if last chunk`, the rest is the chunk. `kind` 1 is a binary DeskBridge message (a v2 frame or an audio packet, exactly as on the relay WebSocket); `kind` 2 is a UTF-8 JSON `{ event, payload }`. The receiver concatenates chunks until the last one; a message over 8 MiB or an unknown kind drops the channel.
3. **Agent → controller**: v2 frames, audio packets, `host:cursor_shape` and `host:cursor` (without `hostId`; the controller knows which host the channel belongs to and ignores any `hostId` in the frame header).
4. **Controller → agent**: `host:frame_ack { seq }`, `host:keyframe_request {}` and `client:input <input>` (the same events the relay sends the agent, so the agent handles them unchanged). `quality` input still goes through the relay, which applies the adaptive cap. The agent accepts only these three events on the channel.
5. Everything else (registration, controller count, Listen on/off, zoom region, fleet, status, monitor list) stays on the relay WebSocket.

## Agent

1. Answers at most one direct connection, and only while exactly one controller is paired: an offer with more controllers gets `close`, and a second controller pairing closes the open one. A relay disconnect closes it too.
2. When the channel opens it switches frames, audio and cursor messages to the channel, sends `host:direct { on: true }`, resets the send window, clears the mailbox and sends a keyframe first, and resends the cursor. When it closes (ICE failure, controller gone, error) it does the same in reverse onto the relay WebSocket and sends `host:direct { on: false }`.
3. Gives up on an attempt whose channel has not opened 15 s after the offer (sends `close`).
4. Uses libdatachannel (C API, data channels only) through `datachannel.dll`, which CI builds with vcpkg (`agent/windows/eng/libdatachannel/`, cached; not committed) and the release bundles into the exe. If the DLL is missing or fails to load, or `DESKBRIDGE_DIRECT=off` is set, the agent does not advertise `direct`.

## Controller

1. After `client:paired` for a host with `direct`, if the browser has `RTCPeerConnection` and Direct is not turned off in the stats panel, it offers a direct connection with the relay's `iceServers`.
2. While the channel is open it sends acks, keyframe requests and input for that host over it, and ignores frames and audio for that host from the relay. Frames from the channel are routed to the paired host whatever their header says.
3. When the channel closes or fails, it goes back to the relay, asks for a keyframe there and tries again later (30 s, doubling to 5 minutes; reset after a connection that worked). Unpairing or switching hosts closes it.
4. The stats panel shows the path (Direct or Relay) and has a switch to turn Direct off for comparison (kept in this browser).

## Known limits

1. One controller at a time: with two controllers paired, everything goes through the relay.
2. A reliable ordered channel still has head-of-line blocking on loss, like TCP; an unreliable channel for frames would need loss recovery and is left for later (and for H.264, T13).
3. With the default empty `iceServers`, only devices on the same network connect directly.
4. Untested against real browsers in CI: the agent's library is tested end to end against itself on the Windows runner; the controller side is unit-tested with a fake `RTCPeerConnection`.
