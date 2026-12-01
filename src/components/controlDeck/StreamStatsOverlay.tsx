import React, { useEffect, useState } from 'react';
import type { FrameStore, StreamStats } from '../../lib/frameCompositor';
import type { ListenStats } from '../../lib/audioPlayback';
import type { TalkStats } from '../../lib/talkCapture';
import { buildStatsRows } from '../../lib/streamStatsRows';
import { isDirectEnabled, onDirectEnabledChange, setDirectEnabled } from '../../lib/directPreference';
import { isVideoEnabled, onVideoEnabledChange, setVideoEnabled } from '../../lib/videoPreference';

interface StreamStatsOverlayProps {
  store: FrameStore;
  hostId: string;
  /** H.264 (T13): the host can send video frames, so the strip offers the switch. */
  h264?: boolean;
  /** `overlay`: floating over the stream (fullscreen). `strip`: compact grid below the stream. */
  variant?: 'overlay' | 'strip';
  containerRef?: React.Ref<HTMLDivElement>;
  /** Listen numbers while listening. */
  audioStats?: () => ListenStats | null;
  /** Talk numbers while talking. */
  talkStats?: () => TalkStats | null;
}

/**
 * Live pipeline numbers: what the phone receives and what the agent reports. The strip also
 * shows the agent diagnostics; the fullscreen overlay keeps to the basics so it stays small.
 */
export function StreamStatsOverlay({ store, hostId, h264, variant = 'overlay', containerRef, audioStats, talkStats }: StreamStatsOverlayProps) {
  const [stats, setStats] = useState<StreamStats>(() => store.get(hostId).stats());
  const [audio, setAudio] = useState<ListenStats | null>(() => audioStats?.() ?? null);
  const [talk, setTalk] = useState<TalkStats | null>(() => talkStats?.() ?? null);
  const [directOn, setDirectOn] = useState(isDirectEnabled);
  useEffect(() => onDirectEnabledChange(setDirectOn), []);
  const [videoOn, setVideoOn] = useState(isVideoEnabled);
  useEffect(() => onVideoEnabledChange(setVideoOn), []);

  useEffect(() => {
    const compositor = store.get(hostId);
    const read = () => {
      setStats(compositor.stats());
      setAudio(audioStats?.() ?? null);
      setTalk(talkStats?.() ?? null);
    };
    read();
    const t = window.setInterval(read, 500);
    return () => window.clearInterval(t);
  }, [store, hostId, audioStats, talkStats]);

  const rows = buildStatsRows(stats, variant === 'strip', audio, talk);

  if (variant === 'strip') {
    return (
      <div
        ref={containerRef}
        className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-4 gap-x-3 gap-y-0.5 px-3 py-2 border-t border-slate-200 dark:border-slate-800 bg-slate-50 dark:bg-slate-950 font-mono text-[11px] leading-4 text-slate-700 dark:text-slate-200"
        aria-live="off"
        aria-label="Stream stats"
      >
        {rows.map(([k, v]) => (
          <div key={k} className="flex justify-between gap-2 min-w-0">
            <span className="text-slate-500 dark:text-slate-400 truncate">{k}</span>
            <span className="tabular-nums truncate">{v}</span>
          </div>
        ))}
        {stats.path && (
          // Direct connection (T15): turn it off to compare with the relay path. Kept in this browser.
          <button
            type="button"
            onClick={() => setDirectEnabled(!directOn)}
            aria-pressed={directOn}
            className="col-span-full mt-1 min-h-10 rounded-md border border-slate-300 dark:border-slate-700 px-2 text-left text-slate-700 dark:text-slate-200"
          >
            Direct connection: {directOn ? 'on (tap to use the relay only)' : 'off (tap to allow)'}
          </button>
        )}
        {h264 && (
          // H.264 (T13): turn it off to compare with JPEG tiles. Kept in this browser.
          <button
            type="button"
            onClick={() => setVideoEnabled(!videoOn)}
            aria-pressed={videoOn}
            className="col-span-full mt-1 min-h-10 rounded-md border border-slate-300 dark:border-slate-700 px-2 text-left text-slate-700 dark:text-slate-200"
          >
            H.264 video: {videoOn ? 'on (tap for JPEG only)' : 'off (tap to allow)'}
          </button>
        )}
      </div>
    );
  }

  return (
    <div
      ref={containerRef}
      className="pointer-events-none absolute top-2 left-2 z-20 rounded-lg bg-black/70 px-2.5 py-1.5 font-mono text-[11px] leading-4 text-slate-100 backdrop-blur-sm"
      aria-live="off"
      aria-label="Stream stats"
    >
      {rows.map(([k, v]) => (
        <div key={k} className="flex justify-between gap-3">
          <span className="text-slate-400">{k}</span>
          <span className="tabular-nums">{v}</span>
        </div>
      ))}
    </div>
  );
}
