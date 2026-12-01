import type { StreamStats } from './frameCompositor';
import type { ListenStats } from './audioPlayback';
import type { TalkStats } from './talkCapture';

export type StatsRow = [label: string, value: string];

export function fmt(n: number | undefined, unit = '', digits = 0): string {
  return n === undefined || !Number.isFinite(n) ? '–' : `${n.toFixed(digits)}${unit}`;
}

const SCALE_LABELS: Record<string, string> = {
  ht: 'halftone',
  coc: 'coarse',
  bil: 'bilinear',
  nn: 'nearest',
  none: '1:1',
};

const KEY_REASON_LABELS: Record<string, string> = {
  req: 'requested',
  init: 'start',
  big: '>50%',
  settle: 'settled',
};

const ENCODER_LABELS: Record<string, string> = { hw: 'hardware', sw: 'software' };

/** The codec row: JPEG tiles, or H.264 with its profile/level string and the agent's encoder. */
export function codecLabel(codec: string | undefined, encoder: string | undefined): string {
  if (!codec) return '–';
  if (codec === 'JPEG') return 'JPEG';
  return `H.264 ${codec.slice(5)}${encoder ? ` (${ENCODER_LABELS[encoder] ?? encoder})` : ''}`;
}

/**
 * Estimated Listen latency, ms: half the frame round trip (PC to phone) plus the audio queued for
 * playback. Undefined until the agent reports an RTT.
 */
export function listenLatencyMs(rttMs: number | undefined, queuedMs: number): number | undefined {
  return rttMs === undefined || !Number.isFinite(rttMs) ? undefined : rttMs / 2 + queuedMs;
}

/**
 * Rows for the stats panel. `detailed` adds the agent diagnostics (capture-thread rates, scaling,
 * mailbox and send timing) that explain a gap between capture speed and sent FPS. `audio` adds the
 * Listen rows while listening, and `talk` the Talk row while talking.
 */
export function buildStatsRows(stats: StreamStats, detailed: boolean, audio?: ListenStats | null, talk?: TalkStats | null): StatsRow[] {
  const a = stats.agent;
  const rows: StatsRow[] = [
    ['FPS', fmt(stats.fps)],
    ['Down', fmt(stats.kbpsIn / 1000, ' Mbps', 2)],
    ['Decode', fmt(stats.decodeMs, ' ms', 1)],
    ['Size', stats.width ? `${stats.width}×${stats.height}` : '–'],
  ];
  // Zoom-aware streaming: the region's stream size and how much sharper it is than the whole picture.
  if (stats.path) rows.push(['Path', stats.path === 'direct' ? 'Direct' : 'Relay']);
  if (stats.codec) rows.push(['Codec', codecLabel(stats.codec, a?.ve)]);
  if (stats.codec && stats.codec !== 'JPEG' && a?.vb !== undefined) rows.push(['Video rate', fmt(a.vb / 1000, ' Mbps', 1)]);
  if (stats.detail) rows.push(['Zoom detail', `${stats.detail.width}×${stats.detail.height} (${fmt(stats.detail.gain, '×', 1)})`]);
  if (a) {
    rows.push(
      ['Agent FPS', fmt(a.sfps, '', 1)],
      ['RTT', fmt(a.rtt, ' ms')],
      ['Queue', a.rtt !== undefined && a.brtt !== undefined ? fmt(Math.max(0, a.rtt - a.brtt), ' ms') : '–'],
      ['Window', fmt(a.win, ' KB')],
      ['Up', fmt(a.kbps !== undefined ? a.kbps / 1000 : undefined, ' Mbps', 2)],
      ['Capture', `${fmt(a.cap, ' ms', 1)}${a.cm ? ` (${a.cm})` : ''}`],
      ['Encode', fmt(a.enc, ' ms', 1)],
      ['Quality', a.q !== undefined ? `${a.q} @ ${a.mw}px` : '–'],
      ['Changed', a.tt ? `${a.ch}/${a.tt} tiles` : '–'],
    );
    if (detailed) {
      const perSec = (n: number | undefined) => fmt(n, '/s', 1);
      rows.push(
        ['Scaling', a.sm ? (SCALE_LABELS[a.sm] ?? a.sm) : '–'],
        ['Cap smooth', fmt(a.caps, ' ms', 1)],
        ['Cap coarse', fmt(a.capc, ' ms', 1)],
        ['Diff', fmt(a.dif, ' ms', 1)],
        ['Cycle', fmt(a.tick, ' ms', 1)],
        ['Captures', perSec(a.cfps)],
        ['Produced', perSec(a.pfps)],
        ['Unchanged', perSec(a.same)],
        ['Dropped', perSec(a.drop)],
        ['Re-diffs', perSec(a.rd)],
        ['Keyframes', `${perSec(a.kf)}${a.kr ? ` (${KEY_REASON_LABELS[a.kr] ?? a.kr})` : ''}`],
        ['Key reqs', perSec(a.kreq)],
        ['Mailbox', fmt(a.age, ' ms')],
        ['Send', fmt(a.snd, ' ms')],
        ['Agent loop', fmt(a.lps, '/s')],
      );
    }
  }
  if (audio) {
    rows.push(
      ['Audio buf', fmt(audio.queuedMs, ' ms')],
      ['Audio late/drop', `${audio.late}/${audio.dropped}`],
      ['Audio latency', fmt(listenLatencyMs(a?.rtt, audio.queuedMs), ' ms')],
    );
    if (detailed) {
      rows.push(['Audio lost', String(audio.lost)], ['Audio out', fmt(audio.outputMs, ' ms')]);
      if (audio.decodeErrors) rows.push(['Audio errors', String(audio.decodeErrors)]);
    }
  }
  // Talk (A2): packets the microphone sent and the ones dropped before sending (a backed-up path).
  if (talk) rows.push(['Talk sent/drop', `${talk.sent}/${talk.dropped}`]);
  if (stats.queued > 1) rows.push(['Pending', String(stats.queued)]);
  if (stats.skipped) rows.push(['Resyncs', String(stats.skipped)]);
  return rows;
}
