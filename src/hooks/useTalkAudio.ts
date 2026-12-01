import { useCallback, useEffect, useRef, useState } from 'react';
import type { HostProfile, TalkState } from '../types/deskbridge';
import type { ListenControl } from './useListenAudio';
import { TalkCapture, TalkPacketizer, checkTalkSupport, createTalkContext, type TalkStats, type TalkSupport } from '../lib/talkCapture';
import { VB_CABLE_URL } from '../lib/talkConfig';

export interface TalkControl {
  /** The host's agent can play into a virtual cable, so the toggle is shown. */
  available: boolean;
  on: boolean;
  /** Short reason the toggle is disabled or Talk stopped, if any. */
  reason: string | null;
  disabled: boolean;
  /** Set when Talk needs VB-CABLE on the PC: where to get it. */
  installUrl: string | null;
  /** Call from the tap's click handler (the AudioContext must start inside a user gesture on iOS). */
  toggle: () => void;
  /** Live numbers for the stats panel, or null when not talking. */
  getStats: () => TalkStats | null;
}

export interface TalkTransport {
  setTalk: (hostId: string, on: boolean) => void;
  setTalkStateHandler: (handler: ((state: TalkState) => void) | null) => void;
  sendTalkPacket: (hostId: string, packet: Uint8Array<ArrayBuffer>) => boolean;
}

const REASONS: Record<NonNullable<TalkState['reason']>, string> = {
  busy: 'Someone else is talking',
  unavailable: 'PC cannot take audio',
};

/**
 * Talk toggle state for the Control Deck (A2): off by default, not persisted, foreground only. Turning it on
 * also turns Listen on (a meeting needs both). Turns itself off for the old host when the host changes or the
 * deck unmounts.
 */
export function useTalkAudio(host: HostProfile | null, listen: ListenControl, transport: TalkTransport): TalkControl {
  const { setTalk, setTalkStateHandler, sendTalkPacket } = transport;
  const hostId = host?.hostId ?? null;
  const available = Boolean(host?.talk);
  const hasCable = Boolean(host?.talkDevice);
  const [support, setSupport] = useState<TalkSupport | null>(null);
  const [on, setOn] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const captureRef = useRef<TalkCapture | null>(null);
  const packetizerRef = useRef<TalkPacketizer | null>(null);
  const talkingHostRef = useRef<string | null>(null);
  /** The relay said yes: packets go out only after that. */
  const grantedRef = useRef(false);

  useEffect(() => {
    if (!available) return;
    let live = true;
    checkTalkSupport().then((s) => {
      if (live) setSupport(s);
    });
    return () => {
      live = false;
    };
  }, [available]);

  /** Stops capturing. `tellRelay` is false when the relay already ended Talk. */
  const stop = useCallback(
    (tellRelay = true) => {
      const id = talkingHostRef.current;
      talkingHostRef.current = null;
      grantedRef.current = false;
      if (id && tellRelay) setTalk(id, false);
      captureRef.current?.close();
      captureRef.current = null;
      setOn(false);
    },
    [setTalk],
  );

  // The relay's answers: a grant lets packets out; a refusal or an end stops the microphone.
  useEffect(() => {
    setTalkStateHandler((state) => {
      if (state.hostId !== talkingHostRef.current) return;
      if (state.on) {
        grantedRef.current = true;
        return;
      }
      stop(false);
      if (state.reason) setNotice(REASONS[state.reason] ?? null);
    });
    return () => setTalkStateHandler(null);
  }, [setTalkStateHandler, stop]);

  const start = useCallback(() => {
    if (!hostId || !support?.ok || !hasCable) return;
    let ctx: AudioContext;
    try {
      ctx = createTalkContext();
    } catch {
      setNotice('Audio unavailable');
      return;
    }
    // Hear the meeting too; Listen's own context also has to start inside this tap.
    if (!listen.on && !listen.disabled) listen.toggle();
    const packetizer = new TalkPacketizer();
    const id = hostId;
    const capture = new TalkCapture(ctx, {
      packet: (opus) => {
        if (!grantedRef.current || talkingHostRef.current !== id) return;
        packetizer.count(sendTalkPacket(id, packetizer.next(id, opus)));
      },
      ended: (reason) => {
        if (captureRef.current !== capture) return;
        stop();
        setNotice(reason);
      },
    });
    captureRef.current = capture;
    packetizerRef.current = packetizer;
    talkingHostRef.current = id;
    grantedRef.current = false;
    setNotice(null);
    setOn(true);
    setTalk(id, true);
    capture.start().catch((err: Error) => {
      if (captureRef.current !== capture) return;
      stop();
      setNotice(err.message || 'No microphone');
    });
  }, [hostId, support, hasCable, listen, sendTalkPacket, setTalk, stop]);

  const toggle = useCallback(() => {
    if (captureRef.current) stop();
    else start();
  }, [start, stop]);

  // Switching hosts or leaving the deck turns Talk off for the old host.
  useEffect(() => {
    setNotice(null);
    return () => stop();
  }, [hostId, stop]);

  // The host stopped offering Talk (an older agent reconnected, or the cable went away).
  useEffect(() => {
    if ((!available || !hasCable) && captureRef.current) stop();
  }, [available, hasCable, stop]);

  // Foreground only: hidden turns Talk off, and it stays off until the next tap.
  useEffect(() => {
    if (!on) return;
    const onVisibility = () => {
      if (document.visibilityState !== 'hidden' || !captureRef.current) return;
      stop();
      setNotice('Tap to talk again');
    };
    document.addEventListener('visibilitychange', onVisibility);
    return () => document.removeEventListener('visibilitychange', onVisibility);
  }, [on, stop]);

  const getStats = useCallback(() => {
    const capture = captureRef.current;
    const packetizer = packetizerRef.current;
    if (!capture || !packetizer) return null;
    const s = packetizer.stats();
    return { sent: s.sent, dropped: s.dropped + capture.dropped };
  }, []);

  const reason = !available
    ? null
    : !hasCable
      ? 'Install VB-CABLE on the PC'
      : support === null
        ? 'Checking…'
        : !support.ok
          ? support.reason
          : notice;

  return {
    available,
    on,
    reason,
    disabled: !available || !hasCable || !support?.ok,
    installUrl: available && !hasCable ? VB_CABLE_URL : null,
    toggle,
    getStats,
  };
}
