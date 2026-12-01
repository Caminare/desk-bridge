/**
 * Listen jitter buffer: decides when each decoded audio packet plays on the AudioContext timeline.
 * Pure logic over timestamps (ms), so it is unit-tested without WebAudio; `listenPlayer.ts` feeds it
 * `AudioContext.currentTime * 1000` and the decoded packet's duration.
 *
 * - Playback starts (and restarts after a gap) `targetMs` ahead of now.
 * - Contiguous packets are scheduled back to back.
 * - More than `maxQueuedMs` queued: packets are dropped until the queue is back at the target.
 * - The queue ran dry with no seq gap: the packet came late (counted), playback restarts at the target.
 * - A seq gap while playing counts the missing packets as lost and restarts at the target if the queue
 *   is shorter than that, otherwise keeps appending (no silence is inserted for the hole).
 * - A long silence (the agent sends nothing while nothing plays) is a fresh start, not lateness or loss.
 */

export interface JitterBufferOptions {
  /** Queue depth to start and restart at, ms. */
  targetMs?: number;
  /** Queue depth above which packets are dropped until back at the target, ms. */
  maxQueuedMs?: number;
  /** A packet must start at least this far ahead of now, or the queue counts as run dry, ms. */
  minLeadMs?: number;
  /** A queue empty for at least this long is silence (fresh start), shorter is a late packet, ms. */
  silenceMs?: number;
}

export type ScheduleResult =
  | { action: 'play'; at: number; restarted: boolean }
  | { action: 'drop'; reason: 'overflow' | 'stale' };

export interface JitterStats {
  /** Audio scheduled but not yet played, ms. */
  queuedMs: number;
  /** Packets that arrived after the queue ran dry (an audible glitch). */
  late: number;
  /** Packets dropped because too much was queued. */
  dropped: number;
  /** Packets missing from the seq sequence while playing. */
  lost: number;
  /** Duplicate or reordered packets ignored. */
  stale: number;
  played: number;
}

/** What the stats panel shows for Listen: the jitter buffer plus the browser's output latency, if known. */
export interface ListenStats extends JitterStats {
  /** AudioContext output latency (device and OS buffers), ms. */
  outputMs?: number;
  decodeErrors: number;
}

export const LISTEN_TARGET_MS = 80;
export const LISTEN_MAX_QUEUED_MS = 300;
/** A backwards seq step within this many packets is a duplicate or reorder; further back the agent restarted. */
const STALE_WINDOW = 64;
/** Forward seq jumps larger than this are a restarted agent, not loss. */
const MAX_COUNTED_GAP = 3000;

/** Signed distance from `prev` to `next` on the uint32 seq circle (positive = `next` is newer). */
export function seqDelta(prev: number, next: number): number {
  const d = (next - prev) >>> 0;
  return d > 0x7fffffff ? d - 0x100000000 : d;
}

/** WebCodecs chunk timestamp for a packet, µs. */
export function chunkTimestampUs(seq: number, durMs: number): number {
  return Math.round(seq * durMs * 1000);
}

export class JitterBuffer {
  readonly targetMs: number;
  readonly maxQueuedMs: number;
  private readonly minLeadMs: number;
  private readonly silenceMs: number;
  /** Timeline position (ms) where the next contiguous packet starts; null before the first packet. */
  private nextAt: number | null = null;
  private lastSeq: number | null = null;
  private draining = false;
  private counts = { late: 0, dropped: 0, lost: 0, stale: 0, played: 0 };

  constructor(opts: JitterBufferOptions = {}) {
    this.targetMs = opts.targetMs ?? LISTEN_TARGET_MS;
    this.maxQueuedMs = opts.maxQueuedMs ?? LISTEN_MAX_QUEUED_MS;
    this.minLeadMs = opts.minLeadMs ?? 5;
    this.silenceMs = opts.silenceMs ?? 250;
  }

  queuedMs(now: number): number {
    return this.nextAt === null ? 0 : Math.max(0, this.nextAt - now);
  }

  /** Decides when the packet `seq` lasting `durMs` plays, given the timeline position `now` (ms). */
  schedule(seq: number, durMs: number, now: number): ScheduleResult {
    const silent = this.nextAt === null || now - this.nextAt >= this.silenceMs;
    let gap = false;
    if (this.lastSeq !== null && !silent) {
      const d = seqDelta(this.lastSeq, seq);
      if (d <= 0 && d > -STALE_WINDOW) {
        this.counts.stale++;
        return { action: 'drop', reason: 'stale' };
      }
      if (d !== 1) {
        gap = true;
        if (d > 1 && d - 1 <= MAX_COUNTED_GAP) this.counts.lost += d - 1;
      }
    }
    this.lastSeq = seq;

    if (silent) {
      this.draining = false;
      return this.play(now + this.targetMs, durMs, true);
    }

    const nextAt = this.nextAt!;
    const queued = Math.max(0, nextAt - now);
    if (this.draining || queued > this.maxQueuedMs) {
      if (queued > this.targetMs) {
        this.draining = true;
        this.counts.dropped++;
        return { action: 'drop', reason: 'overflow' };
      }
      this.draining = false;
    }

    if (nextAt < now + this.minLeadMs) {
      if (!gap) this.counts.late++;
      return this.play(now + this.targetMs, durMs, true);
    }
    if (gap) {
      const at = Math.max(nextAt, now + this.targetMs);
      return this.play(at, durMs, at > nextAt);
    }
    return this.play(nextAt, durMs, false);
  }

  private play(at: number, durMs: number, restarted: boolean): ScheduleResult {
    this.nextAt = at + durMs;
    this.counts.played++;
    return { action: 'play', at, restarted };
  }

  stats(now: number): JitterStats {
    return { queuedMs: this.queuedMs(now), ...this.counts };
  }

  /** Forgets the timeline (context suspended or restarted); counters are kept. */
  reset(): void {
    this.nextAt = null;
    this.lastSeq = null;
    this.draining = false;
  }
}
