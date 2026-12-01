import { useCallback, useEffect, useRef, useState } from 'react';
import type { ActivityLogEntry, CursorPosition, CursorShape, DirectIceServer, HostProfile, RemoteInputEvent, TalkState } from '../types/deskbridge';
import { apiFetch, notifyUnauthorized } from '../lib/auth';
import { FrameStore } from '../lib/frameCompositor';
import { formatChord } from '../lib/keyboardInput';
import { LOCK_WARNING, isLockingInput, locksOnWinL } from '../lib/remoteInput';
import { RemoteCursorStore, activeMonitorSize } from '../lib/remoteCursor';
import { AUDIO_PACKET, parseAudioPacket } from '../lib/audioProtocol';
import type { AudioSink } from '../lib/listenPlayer';
import type { RegionRect } from '../lib/zoomRegion';
import { DirectLink, canUseDirect, directRetryDelayMs, type DirectSignalIn } from '../lib/directLink';
import { isDirectEnabled, onDirectEnabledChange } from '../lib/directPreference';
import { TALK_DEFAULTS } from '../lib/talkConfig';
import { canDecodeH264 } from '../lib/h264Decoder';
import { isVideoEnabled, onVideoEnabledChange } from '../lib/videoPreference';

/** How often thumbnails (fleet cards, AI previews) are refreshed from the live canvas. */
const SNAPSHOT_INTERVAL_MS = 2000;

function getWsEndpoint(): string {
  const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
  return `${proto}//${window.location.host}/ws`;
}

export function useDeskBridgeSocket() {
  const wsRef = useRef<WebSocket | null>(null);
  const reconnectTimerRef = useRef<number | null>(null);
  // Direct connection (T15): the data channel to the paired host, its ICE servers and the retry schedule.
  const directRef = useRef<DirectLink | null>(null);
  const directIceRef = useRef<Record<string, DirectIceServer[]>>({});
  const directRetryRef = useRef<{ failures: number; timer: number | null }>({ failures: 0, timer: null });
  const disposedRef = useRef(false);
  const activeHostIdRef = useRef<string | null>(null);
  const blobUrlsByHostRef = useRef<Record<string, string>>({});
  const snapshotVersionRef = useRef<Record<string, number>>({});
  // Live frames are composited onto per-host canvases outside React state, so a new
  // frame does not re-render the app. Only throttled snapshots go into state.
  const frameStoreRef = useRef<FrameStore | null>(null);
  // H.264 (T13): whether this browser decodes it (checked once), hosts whose video kept failing to decode, and
  // the function that tells the relay (set below, once the socket helpers exist).
  const h264SupportRef = useRef<Promise<boolean> | null>(null);
  const videoFailedRef = useRef<Set<string>>(new Set());
  const reportVideoRef = useRef<((hostId: string, host?: HostProfile) => void) | null>(null);
  if (!frameStoreRef.current) {
    frameStoreRef.current = new FrameStore(
      (hostId) => {
        const link = directRef.current;
        if (link?.isOpen && link.hostId === hostId && link.sendJson('host:keyframe_request', {})) return;
        const ws = wsRef.current;
        if (ws && ws.readyState === WebSocket.OPEN) {
          ws.send(JSON.stringify({ event: 'client:keyframe_request', payload: { hostId } }));
        }
      },
      (hostId) => {
        // This browser claims H.264 support but cannot decode the host's stream: JPEG tiles for the session.
        videoFailedRef.current.add(hostId);
        reportVideoRef.current?.(hostId);
      },
    );
  }
  const frameStore = frameStoreRef.current;
  // Cursor positions arrive up to 60 times a second: keep them out of React state too.
  const cursorStoreRef = useRef<RemoteCursorStore | null>(null);
  if (!cursorStoreRef.current) cursorStoreRef.current = new RemoteCursorStore();
  const cursorStore = cursorStoreRef.current;
  const hostLastMetaAtRef = useRef<Record<string, { ts: number; win?: string }>>({});
  // Listen: the player that receives audio packets, and the host we asked to listen to (re-sent after a reconnect).
  const audioSinkRef = useRef<AudioSink | null>(null);
  const listenHostRef = useRef<string | null>(null);
  // Talk: the host we asked to talk to (re-sent after a reconnect) and who hears the relay's answers.
  const talkHostRef = useRef<string | null>(null);
  const talkStateHandlerRef = useRef<((state: TalkState) => void) | null>(null);
  /** The zoom region asked for, resent after a (re)pair since the relay forgets it. */
  const regionRef = useRef<{ hostId: string; rect: RegionRect } | null>(null);

  const [wsConnected, setWsConnected] = useState(false);
  const [hosts, setHosts] = useState<HostProfile[]>([]);
  const [activeHostId, setActiveHostId] = useState<string | null>(null);
  const [framesByHost, setFramesByHost] = useState<Record<string, string>>({});
  const [pairError, setPairError] = useState<string | null>(null);
  const [activityLog, setActivityLog] = useState<ActivityLogEntry[]>([]);

  activeHostIdRef.current = activeHostId;
  const hostsRef = useRef<HostProfile[]>([]);
  hostsRef.current = hosts;

  const appendActivity = useCallback(
    (hostId: string, source: ActivityLogEntry['source'], summary: string) => {
      setActivityLog((prev) => [
        {
          id: `act-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
          timestamp: Date.now(),
          hostId,
          source,
          summary,
        },
        ...prev.slice(0, 39),
      ]);
    },
    [],
  );

  const sendWs = useCallback((event: string, payload: Record<string, unknown>) => {
    const ws = wsRef.current;
    if (ws && ws.readyState === WebSocket.OPEN) {
      ws.send(JSON.stringify({ event, payload }));
      return true;
    }
    return false;
  }, []);

  const applyHostMeta = useCallback((hostId: string, activeWindow?: string, cpuUsage?: number, memoryUsage?: number) => {
    const now = Date.now();
    const prevMeta = hostLastMetaAtRef.current[hostId];
    const winChanged = activeWindow !== undefined && prevMeta?.win !== activeWindow;
    if (!winChanged && prevMeta && now - prevMeta.ts < 2000) {
      return;
    }
    hostLastMetaAtRef.current[hostId] = { ts: now, win: activeWindow ?? prevMeta?.win };
    setHosts((prev) =>
      prev.map((h) =>
        h.hostId === hostId
          ? {
              ...h,
              status: 'online',
              lastSeen: now,
              activeWindow: activeWindow ?? h.activeWindow,
              cpuUsage: cpuUsage ?? h.cpuUsage,
              memoryUsage: memoryUsage ?? h.memoryUsage,
            }
          : h,
      ),
    );
  }, []);

  /** Acks a drawn frame on the path it came from. */
  const sendFrameAck = useCallback((hostId: string, seq: number, viaDirect: boolean) => {
    const link = directRef.current;
    if (viaDirect && link?.isOpen && link.hostId === hostId && link.sendJson('host:frame_ack', { seq })) return;
    const ws = wsRef.current;
    if (ws && ws.readyState === WebSocket.OPEN) {
      ws.send(JSON.stringify({ event: 'client:frame_ack', payload: { hostId, seq } }));
    }
  }, []);

  /**
   * A binary frame or audio packet. `directHostId` is set for messages from the data channel: they belong to
   * that host whatever their header says. Relay messages for a host with an open channel are stale and dropped.
   */
  const handleBinary = useCallback(
    (buf: ArrayBuffer, directHostId: string | null) => {
      if (buf.byteLength <= 4) return;
      const view = new DataView(buf);
      if (view.getUint8(0) !== 0x44) return;
      const link = directRef.current;
      const directOpenFor = link?.isOpen ? link.hostId : null;
      if (view.getUint8(1) === AUDIO_PACKET) {
        // Audio never touches the frame path; it only plays for the host on screen while listening.
        const sink = audioSinkRef.current;
        if (!sink || sink.hostId !== activeHostIdRef.current) return;
        if (directHostId ? directHostId !== sink.hostId : directOpenFor === sink.hostId) return;
        const bytes = new Uint8Array(buf);
        const packet = parseAudioPacket(bytes);
        if (packet && (directHostId || packet.header.hostId === sink.hostId)) sink.push(packet, bytes);
        return;
      }
      const headerLen = view.getUint16(2, false);
      if (buf.byteLength < 4 + headerLen) return;
      let meta: { hostId?: string; activeWindow?: string };
      try {
        meta = JSON.parse(new TextDecoder().decode(new Uint8Array(buf, 4, headerLen)));
      } catch {
        return;
      }
      const hostId = directHostId ?? meta.hostId;
      if (!hostId) return;
      if (!directHostId && directOpenFor === hostId) return;
      applyHostMeta(hostId, meta.activeWindow);

      // Ack only after the frame is on the canvas, so the agent paces to what we can display.
      frameStore
        .get(hostId)
        .applyBinary(buf)
        .then((result) => {
          if (result.seq !== undefined) sendFrameAck(hostId, result.seq, directHostId !== null);
        });
    },
    [applyHostMeta, frameStore, sendFrameAck],
  );

  /** JSON the agent sent on the data channel: only cursor messages, always for the channel's host. */
  const handleDirectJson = useCallback(
    (hostId: string, event: string, payload: unknown) => {
      if (!payload || typeof payload !== 'object') return;
      const { hostId: _ignored, ...data } = payload as Record<string, unknown>;
      if (event === 'host:cursor_shape') cursorStore.get(hostId).onShape(data as unknown as CursorShape);
      else if (event === 'host:cursor') cursorStore.get(hostId).onRemote(data as unknown as CursorPosition, performance.now());
    },
    [cursorStore],
  );

  /** Ends the direct connection on purpose (unpair, host switch, switched off): no retry. */
  const closeDirect = useCallback((reason: string) => {
    const retry = directRetryRef.current;
    if (retry.timer !== null) window.clearTimeout(retry.timer);
    retry.timer = null;
    const link = directRef.current;
    directRef.current = null;
    link?.close(reason);
  }, []);

  /** Offers a direct connection to the paired host when it, the relay and this browser support one. */
  const startDirect = useCallback(
    (hostId: string) => {
      const host = hostsRef.current.find((h) => h.hostId === hostId);
      const iceServers = directIceRef.current[hostId];
      if (!host?.direct || !iceServers || !isDirectEnabled() || !canUseDirect()) return;
      const current = directRef.current;
      if (current && !current.isClosed && current.hostId === hostId) return;
      closeDirect('replaced');
      frameStore.get(hostId).path = 'relay';
      const link: DirectLink = new DirectLink(hostId, iceServers, {
        signal: (signal) => sendWs('client:rtc', { hostId, ...signal }),
        open: () => {
          directRetryRef.current.failures = 0;
          frameStore.get(hostId).path = 'direct';
        },
        closed: (_reason, wasOpen) => {
          frameStore.get(hostId).path = 'relay';
          if (wasOpen) {
            // Frames lost on the channel: resync on the relay (the agent sends a keyframe there too).
            const ws = wsRef.current;
            if (ws && ws.readyState === WebSocket.OPEN) {
              ws.send(JSON.stringify({ event: 'client:keyframe_request', payload: { hostId } }));
            }
          }
          // Closed on purpose (closeDirect cleared the ref first): no retry.
          if (directRef.current !== link) return;
          directRef.current = null;
          const retry = directRetryRef.current;
          retry.failures = wasOpen ? 1 : retry.failures + 1;
          retry.timer = window.setTimeout(() => {
            retry.timer = null;
            if (activeHostIdRef.current === hostId && wsRef.current?.readyState === WebSocket.OPEN) startDirect(hostId);
          }, directRetryDelayMs(retry.failures));
        },
        binary: (buf) => handleBinary(buf, hostId),
        json: (event, payload) => handleDirectJson(hostId, event, payload),
      });
      directRef.current = link;
      void link.start();
    },
    [closeDirect, frameStore, handleBinary, handleDirectJson, sendWs],
  );

  const connect = useCallback(() => {
    if (disposedRef.current) return;
    if (wsRef.current && (wsRef.current.readyState === WebSocket.OPEN || wsRef.current.readyState === WebSocket.CONNECTING)) {
      return;
    }

    const ws = new WebSocket(getWsEndpoint());
    ws.binaryType = 'arraybuffer';
    wsRef.current = ws;

    ws.onopen = () => {
      setWsConnected(true);
      ws.send(JSON.stringify({ event: 'client:subscribe_fleet', payload: {} }));
      if (activeHostIdRef.current) {
        ws.send(JSON.stringify({ event: 'client:pair', payload: { hostId: activeHostIdRef.current } }));
      }
    };

    ws.onmessage = (evt) => {
      if (evt.data instanceof ArrayBuffer) {
        handleBinary(evt.data, null);
        return;
      }

      let msg: { event?: string; payload?: unknown };
      try {
        msg = JSON.parse(String(evt.data));
      } catch {
        return;
      }

      if (msg.event === 'auth:required') {
        notifyUnauthorized();
      } else if (msg.event === 'fleet:update' && Array.isArray(msg.payload)) {
        const list = msg.payload as HostProfile[];
        setHosts(list);
      } else if (msg.event === 'client:paired' && msg.payload) {
        const data = msg.payload as { host: HostProfile; latestFrame?: string | null; iceServers?: DirectIceServer[] };
        setPairError(null);
        setActiveHostId(data.host.hostId);
        if (data.latestFrame) {
          frameStore.get(data.host.hostId).applyImageUrl(data.latestFrame);
          setFramesByHost((prev) => ({ ...prev, [data.host.hostId]: data.latestFrame! }));
        }
        setHosts((prev) => {
          const exists = prev.some((h) => h.hostId === data.host.hostId);
          return exists
            ? prev.map((h) => (h.hostId === data.host.hostId ? data.host : h))
            : [data.host, ...prev];
        });
        appendActivity(data.host.hostId, 'system', `Connected to ${data.host.name}`);
        if (data.host.direct && Array.isArray(data.iceServers)) {
          directIceRef.current[data.host.hostId] = data.iceServers;
          hostsRef.current = [data.host, ...hostsRef.current.filter((h) => h.hostId !== data.host.hostId)];
          startDirect(data.host.hostId);
        }
        // A reconnected socket starts with no listeners on the relay: ask again.
        if (listenHostRef.current === data.host.hostId && data.host.audio) {
          ws.send(JSON.stringify({ event: 'client:listen', payload: { hostId: data.host.hostId, on: true } }));
        }
        // The relay forgot the talker with the old socket: ask again.
        if (talkHostRef.current === data.host.hostId && data.host.talk) {
          ws.send(JSON.stringify({ event: 'client:talk', payload: { hostId: data.host.hostId, on: true } }));
        }
        // Pairing resets the zoom region on the relay too.
        const region = regionRef.current;
        if (region && region.hostId === data.host.hostId && data.host.region) {
          ws.send(JSON.stringify({ event: 'client:region', payload: { hostId: region.hostId, rect: region.rect } }));
        }
        // H.264: the relay keeps this controller on JPEG until it says it can decode video.
        if (data.host.h264) reportVideoRef.current?.(data.host.hostId, data.host);
      } else if (msg.event === 'client:rtc' && msg.payload) {
        const data = msg.payload as DirectSignalIn & { hostId: string };
        const link = directRef.current;
        if (link && link.hostId === data.hostId) void link.handleSignal(data);
      } else if (msg.event === 'client:talk_state' && msg.payload) {
        const state = msg.payload as TalkState;
        if (!state.on && talkHostRef.current === state.hostId) talkHostRef.current = null;
        talkStateHandlerRef.current?.(state);
      } else if (msg.event === 'client:pair_error' && msg.payload) {
        const err = msg.payload as { error: string };
        setPairError(err.error || 'Could not pair with that workstation.');
      } else if (msg.event === 'host:frame' && msg.payload) {
        const data = msg.payload as {
          hostId: string;
          frame: string;
          seq?: number;
          timestamp?: number;
          activeWindow?: string;
          cpuUsage?: number;
          memoryUsage?: number;
        };
        applyHostMeta(data.hostId, data.activeWindow, data.cpuUsage, data.memoryUsage);
        if (data.frame) {
          frameStore
            .get(data.hostId)
            .applyImageUrl(data.frame)
            .then(() => {
              if (ws.readyState === WebSocket.OPEN) {
                ws.send(
                  JSON.stringify({
                    event: 'client:frame_ack',
                    payload: { hostId: data.hostId, seq: data.seq, timestamp: data.timestamp },
                  }),
                );
              }
            });
        }
      } else if (msg.event === 'host:cursor_shape' && msg.payload) {
        const { hostId, ...shape } = msg.payload as CursorShape & { hostId: string };
        cursorStore.get(hostId).onShape(shape);
      } else if (msg.event === 'host:cursor' && msg.payload) {
        const { hostId, ...position } = msg.payload as CursorPosition & { hostId: string };
        cursorStore.get(hostId).onRemote(position, performance.now());
      } else if (msg.event === 'host:status' && msg.payload) {
        const data = msg.payload as { hostId: string; status: HostProfile['status'] };
        if (data.status === 'offline' && directRef.current?.hostId === data.hostId) closeDirect('host offline');
        setHosts((prev) =>
          prev.map((h) => (h.hostId === data.hostId ? { ...h, status: data.status } : h)),
        );
      }
    };

    ws.onclose = (evt) => {
      setWsConnected(false);
      // The agent drops its side with the relay; pairing again offers a new one.
      closeDirect('relay disconnected');
      if (reconnectTimerRef.current) window.clearTimeout(reconnectTimerRef.current);
      if (disposedRef.current) return;
      if (evt.code === 4401) {
        notifyUnauthorized();
        return;
      }
      reconnectTimerRef.current = window.setTimeout(connect, 2500);
    };
  }, [appendActivity, applyHostMeta, frameStore, cursorStore, handleBinary, startDirect, closeDirect]);

  useEffect(() => {
    disposedRef.current = false;
    connect();
    const urlsMap = blobUrlsByHostRef.current;
    return () => {
      disposedRef.current = true;
      if (reconnectTimerRef.current) window.clearTimeout(reconnectTimerRef.current);
      closeDirect('closed');
      wsRef.current?.close();
      Object.values(urlsMap).forEach((u) => URL.revokeObjectURL(u));
    };
  }, [connect, closeDirect]);

  /**
   * H.264 (T13): tells the relay whether this controller takes video frames from the host: when the browser
   * decodes H.264, the stats panel switch allows it, and the host's stream has not kept failing here.
   */
  const reportVideo = useCallback((hostId: string, profile?: HostProfile) => {
    const host = profile ?? hostsRef.current.find((h) => h.hostId === hostId);
    if (!host?.h264) return;
    h264SupportRef.current ??= canDecodeH264();
    void h264SupportRef.current.then((supported) => {
      const ws = wsRef.current;
      if (activeHostIdRef.current !== hostId || !ws || ws.readyState !== WebSocket.OPEN) return;
      const h264 = supported && isVideoEnabled() && !videoFailedRef.current.has(hostId);
      ws.send(JSON.stringify({ event: 'client:video', payload: { hostId, h264 } }));
    });
  }, []);
  reportVideoRef.current = reportVideo;

  // The stats panel's H.264 switch: answer again for the paired host.
  useEffect(
    () =>
      onVideoEnabledChange(() => {
        if (activeHostIdRef.current) reportVideo(activeHostIdRef.current);
      }),
    [reportVideo],
  );

  // The stats panel's Direct switch: drop the channel at once, or offer one again for the paired host.
  useEffect(
    () =>
      onDirectEnabledChange((on) => {
        if (!on) closeDirect('switched off');
        else if (activeHostIdRef.current) {
          directRetryRef.current.failures = 0;
          startDirect(activeHostIdRef.current);
        }
      }),
    [closeDirect, startDirect],
  );

  // Refresh thumbnails from the live canvases (only for hosts that drew something new).
  useEffect(() => {
    const timer = window.setInterval(async () => {
      for (const [hostId, compositor] of frameStore.entries()) {
        if (!compositor.hasImage || snapshotVersionRef.current[hostId] === compositor.version) continue;
        snapshotVersionRef.current[hostId] = compositor.version;
        const blob = await compositor.toBlob();
        if (!blob) continue;
        const url = URL.createObjectURL(blob);
        const prev = blobUrlsByHostRef.current[hostId];
        blobUrlsByHostRef.current[hostId] = url;
        setFramesByHost((p) => ({ ...p, [hostId]: url }));
        if (prev) window.setTimeout(() => URL.revokeObjectURL(prev), 1500);
      }
    }, SNAPSHOT_INTERVAL_MS);
    return () => window.clearInterval(timer);
  }, [frameStore]);

  const pairHostById = useCallback(
    (hostId: string) => {
      setPairError(null);
      if (activeHostIdRef.current && activeHostIdRef.current !== hostId) {
        if (directRef.current?.hostId === activeHostIdRef.current) closeDirect('host switched');
        sendWs('client:unpair', { hostId: activeHostIdRef.current });
      }
      setActiveHostId(hostId);
      sendWs('client:pair', { hostId });
    },
    [sendWs, closeDirect],
  );

  /** Turns Listen on or off for a host on the relay (the agent captures while anyone listens). */
  const setListen = useCallback(
    (hostId: string, on: boolean) => {
      if (on) listenHostRef.current = hostId;
      else if (listenHostRef.current === hostId) listenHostRef.current = null;
      sendWs('client:listen', { hostId, on });
    },
    [sendWs],
  );

  /** Turns Talk on or off for a host on the relay; the answer arrives as a `TalkState`. */
  const setTalk = useCallback(
    (hostId: string, on: boolean) => {
      if (on) talkHostRef.current = hostId;
      else if (talkHostRef.current === hostId) talkHostRef.current = null;
      sendWs('client:talk', { hostId, on });
    },
    [sendWs],
  );

  const setTalkStateHandler = useCallback((handler: ((state: TalkState) => void) | null) => {
    talkStateHandlerRef.current = handler;
  }, []);

  /**
   * Sends one Talk audio packet: on the direct connection when it is open for that host, otherwise on the
   * relay socket. Returns false (the packet is dropped, never queued) when the chosen path is backed up.
   */
  const sendTalkPacket = useCallback((hostId: string, packet: Uint8Array<ArrayBuffer>): boolean => {
    const link = directRef.current;
    if (link?.isOpen && link.hostId === hostId) return link.sendBinary(packet, TALK_DEFAULTS.maxRelayBacklogBytes);
    const ws = wsRef.current;
    if (!ws || ws.readyState !== WebSocket.OPEN || ws.bufferedAmount >= TALK_DEFAULTS.maxRelayBacklogBytes) return false;
    ws.send(packet);
    return true;
  }, []);

  /** Zoom-aware streaming: asks the relay to stream just this part of the host's screen (null = whole screen). */
  const setRegion = useCallback(
    (hostId: string, rect: RegionRect | null) => {
      regionRef.current = rect ? { hostId, rect } : null;
      sendWs('client:region', { hostId, rect });
    },
    [sendWs],
  );

  const setAudioSink = useCallback((sink: AudioSink | null) => {
    audioSinkRef.current = sink;
  }, []);

  const pairByQrOrCode = useCallback(
    async (rawInput: string): Promise<HostProfile | null> => {
      setPairError(null);
      const res = await apiFetch('/api/hosts/pair-code', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ code: rawInput }),
      });
      const data = await res.json();
      if (!res.ok) {
        const message = data.error || 'Pairing code not found.';
        setPairError(message);
        throw new Error(message);
      }
      const host = data.host as HostProfile;
      if (data.latestFrame) {
        frameStore.get(host.hostId).applyImageUrl(data.latestFrame);
        setFramesByHost((prev) => ({ ...prev, [host.hostId]: data.latestFrame }));
      }
      pairHostById(host.hostId);
      return host;
    },
    [pairHostById, frameStore],
  );

  const sendRemoteInput = useCallback(
    (input: RemoteInputEvent, targetHostId?: string, source: ActivityLogEntry['source'] = 'touch') => {
      const hostId = targetHostId || activeHostIdRef.current;
      if (!hostId) return false;
      // Locking a real PC can't be undone remotely (secure desktop), so confirm first. Covers the
      // Lock PC button, typed combos, the keyboard's sticky Win key and the physical keyboard
      // (which sends Win+L as a chord once it sees KeyL go down with Win held). On a Mac, Win+L is
      // Cmd+L (the address bar), so nothing locks.
      const target = hostsRef.current.find((h) => h.hostId === hostId);
      if (isLockingInput(input) && locksOnWinL(target?.agentType) && !window.confirm(LOCK_WARNING)) {
        return false;
      }
      // Input goes on the direct channel when one is open; quality stays on the relay, which applies the adaptive cap.
      const link = directRef.current;
      const sent =
        (input.type !== 'quality' && link?.isOpen && link.hostId === hostId && link.sendJson('client:input', input)) ||
        sendWs('client:input', { hostId, input });
      // Every pointer input passes here, so the prediction sees exactly what the agent will apply.
      if (sent && target?.clientCursor) cursorStore.get(hostId).onLocalInput(input, activeMonitorSize(target), performance.now());
      // Key events (physical keyboard) would flood the log, so they are left out.
      if (sent && input.type !== 'mousemove' && input.type !== 'quality' && input.type !== 'key') {
        const summary =
          input.type === 'click'
            ? `${input.double ? 'Double-click' : `${input.button} click`}`
            : input.type === 'text'
              ? `Typed "${input.text.slice(0, 32)}"`
              : input.type === 'chord'
                ? `${input.modifiers.length > 0 ? 'Shortcut' : 'Key'} ${formatChord(input)}`
                : input.type === 'launch'
                  ? `Launched ${input.target}`
                  : input.type === 'shell'
                    ? `Ran ${input.command.slice(0, 32)}`
                    : input.type === 'scroll'
                      ? `Scrolled ${input.deltaY > 0 ? 'down' : 'up'}`
                      : `Key ${input.type}`;
        appendActivity(hostId, source, summary);
      }
      return sent;
    },
    [appendActivity, sendWs, cursorStore],
  );

  const renameHost = useCallback(async (hostId: string, name: string, groupLabel: string) => {
    const res = await apiFetch(`/api/hosts/${encodeURIComponent(hostId)}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, groupLabel }),
    });
    if (res.ok) {
      const data = (await res.json()) as { host: HostProfile };
      setHosts((prev) => prev.map((h) => (h.hostId === hostId ? data.host : h)));
    }
  }, []);

  const removeHost = useCallback(async (hostId: string) => {
    const res = await apiFetch(`/api/hosts/${encodeURIComponent(hostId)}`, { method: 'DELETE' });
    if (res.ok) {
      setHosts((prev) => prev.filter((h) => h.hostId !== hostId));
      if (activeHostIdRef.current === hostId) {
        setActiveHostId(null);
      }
    }
  }, []);

  const activeHost = hosts.find((h) => h.hostId === activeHostId) || null;
  const activeFrame = activeHostId ? framesByHost[activeHostId] || null : null;

  return {
    wsConnected,
    hosts,
    activeHost,
    activeHostId,
    activeFrame,
    framesByHost,
    frameStore,
    cursorStore,
    pairError,
    activityLog,
    pairHostById,
    pairByQrOrCode,
    sendRemoteInput,
    renameHost,
    removeHost,
    setPairError,
    setListen,
    setAudioSink,
    setRegion,
    setTalk,
    setTalkStateHandler,
    sendTalkPacket,
  };
}
