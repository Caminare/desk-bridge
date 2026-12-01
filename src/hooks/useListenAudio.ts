import { useCallback, useEffect, useRef, useState } from 'react';
import type { HostProfile } from '../types/deskbridge';
import type { ListenStats } from '../lib/audioPlayback';
import {
  ListenPlayer,
  checkListenSupport,
  createListenContext,
  type AudioSink,
  type ListenSupport,
} from '../lib/listenPlayer';

export interface ListenControl {
  /** The host can stream audio, so the toggle is shown. */
  available: boolean;
  on: boolean;
  /** Short reason the toggle is disabled or Listen stopped, if any. */
  reason: string | null;
  disabled: boolean;
  /** Call from the tap's click handler (the AudioContext must start inside a user gesture on iOS). */
  toggle: () => void;
  /** Live numbers for the stats panel, or null when not listening. */
  getStats: () => ListenStats | null;
}

/**
 * Listen toggle state for the Control Deck: off by default, not persisted, foreground only. Turns itself
 * off for the old host when the host changes or the deck unmounts.
 */
export function useListenAudio(
  host: HostProfile | null,
  setListen: (hostId: string, on: boolean) => void,
  setAudioSink: (sink: AudioSink | null) => void,
): ListenControl {
  const hostId = host?.hostId ?? null;
  const available = Boolean(host?.audio);
  const [support, setSupport] = useState<ListenSupport | null>(null);
  const [on, setOn] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const playerRef = useRef<ListenPlayer | null>(null);
  const listeningHostRef = useRef<string | null>(null);

  useEffect(() => {
    if (!available) return;
    let live = true;
    checkListenSupport().then((s) => {
      if (live) setSupport(s);
    });
    return () => {
      live = false;
    };
  }, [available]);

  const stop = useCallback(() => {
    const id = listeningHostRef.current;
    listeningHostRef.current = null;
    if (id) setListen(id, false);
    setAudioSink(null);
    playerRef.current?.close();
    playerRef.current = null;
    setOn(false);
  }, [setListen, setAudioSink]);

  const start = useCallback(() => {
    if (!hostId || !support?.ok) return;
    let player: ListenPlayer;
    try {
      player = new ListenPlayer(createListenContext());
    } catch {
      setNotice('Audio unavailable');
      return;
    }
    playerRef.current = player;
    listeningHostRef.current = hostId;
    setAudioSink({ hostId, push: (packet, bytes) => player.push(packet, bytes) });
    setListen(hostId, true);
    setNotice(null);
    setOn(true);
  }, [hostId, support, setListen, setAudioSink]);

  const toggle = useCallback(() => {
    if (playerRef.current) stop();
    else start();
  }, [start, stop]);

  // Switching hosts or leaving the deck turns Listen off for the old host.
  useEffect(() => {
    setNotice(null);
    return () => stop();
  }, [hostId, stop]);

  // The host stopped advertising audio (e.g. an older agent reconnected).
  useEffect(() => {
    if (!available && playerRef.current) stop();
  }, [available, stop]);

  // Foreground only: hidden turns capture off and pauses playback; visible again resumes.
  useEffect(() => {
    if (!on) return;
    const onVisibility = () => {
      const player = playerRef.current;
      const id = listeningHostRef.current;
      if (!player || !id) return;
      if (document.visibilityState === 'hidden') {
        setListen(id, false);
        player.suspend();
        return;
      }
      player.resume().then((running) => {
        if (playerRef.current !== player || document.visibilityState !== 'visible') return;
        if (!running) {
          // The browser wants a fresh tap before it plays again.
          stop();
          setNotice('Tap to resume');
          return;
        }
        setListen(id, true);
      });
    };
    document.addEventListener('visibilitychange', onVisibility);
    return () => document.removeEventListener('visibilitychange', onVisibility);
  }, [on, setListen, stop]);

  const getStats = useCallback(() => playerRef.current?.stats() ?? null, []);

  const reason = !available
    ? null
    : support === null
      ? 'Checking…'
      : !support.ok
        ? support.reason
        : notice;

  return {
    available,
    on,
    reason,
    disabled: !available || !support?.ok,
    toggle,
    getStats,
  };
}
