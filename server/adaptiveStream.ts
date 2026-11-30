/**
 * Adaptive stream quality, driven by how long a full-screen frame (a keyframe)
 * takes to reach the controller and be drawn: the relay times each keyframe
 * from forwarding to the controller's ack.
 *
 * The agent paces its sends to what the path delivers, so queuing no longer
 * builds up and is not a quality signal. The owner prefers a sharp picture at
 * fewer frames over a soft, smooth one (Decision 2026-11-28), so quality drops
 * only when even a single full screen takes too long, and climbs back once
 * keyframes arrive quickly again, never above the user's chosen cap.
 */

export interface QualityLevel {
  maxWidth: number;
  jpegQuality: number;
}

/** Index 0 is the best quality. */
export const QUALITY_LADDER: readonly QualityLevel[] = [
  { maxWidth: 1920, jpegQuality: 80 },
  { maxWidth: 1600, jpegQuality: 75 },
  { maxWidth: 1366, jpegQuality: 68 },
  { maxWidth: 1152, jpegQuality: 62 },
  { maxWidth: 960, jpegQuality: 55 },
  { maxWidth: 800, jpegQuality: 48 },
  { maxWidth: 640, jpegQuality: 40 },
];

const LOWEST = QUALITY_LADDER.length - 1;

/** Best ladder level whose width does not exceed `maxWidth`. */
export function capLevelFor(maxWidth: number): number {
  const idx = QUALITY_LADDER.findIndex((l) => l.maxWidth <= maxWidth);
  return idx === -1 ? LOWEST : idx;
}

export interface AdaptiveOptions {
  /** Step down when a keyframe took longer than this to reach the controller. */
  slowKeyframeMs?: number;
  /** Minimum time between step-downs (lets the smaller frames take effect). */
  downHoldMs?: number;
  /** A keyframe faster than this counts towards stepping back up. */
  fastKeyframeMs?: number;
  /** Quick keyframes in a row needed to step up. */
  fastStreak?: number;
  /** Minimum time since the last change before stepping up. */
  upHoldMs?: number;
}

/** At most this much of the agent's baseline is subtracted: its minimum RTT climbs to seconds on a congested path. */
const MAX_BASELINE_MS = 500;
/** Longest wait between quiet-screen probes after repeated failures. */
const MAX_PROBE_WAIT_MS = 120_000;

export class AdaptiveQuality {
  /** Current ladder index. */
  level: number;
  /** Best index allowed by the user's preset. */
  cap: number;
  private readonly slowKeyframe: number;
  private readonly downHold: number;
  private readonly fastKeyframe: number;
  private readonly fastNeeded: number;
  private readonly upHold: number;
  private lastChange = -Infinity;
  private streak = 0;
  private lastKeyframeAt = -Infinity;
  private probeWait: number;
  private lastChangeWasProbe = false;

  constructor(capMaxWidth = 1152, opts: AdaptiveOptions = {}) {
    this.cap = capLevelFor(capMaxWidth);
    this.level = this.cap;
    this.slowKeyframe = opts.slowKeyframeMs ?? 1500;
    this.downHold = opts.downHoldMs ?? 3000;
    this.fastKeyframe = opts.fastKeyframeMs ?? 600;
    this.fastNeeded = opts.fastStreak ?? 2;
    this.upHold = opts.upHoldMs ?? 10_000;
    this.probeWait = this.upHold;
  }

  get current(): QualityLevel {
    return QUALITY_LADDER[this.level];
  }

  /** User picked a preset. Returns the level to apply now. */
  setCap(maxWidth: number, now = Date.now()): QualityLevel {
    this.cap = capLevelFor(maxWidth);
    // Try the new cap straight away; slow keyframes step it down if the link cannot carry it.
    this.level = this.cap;
    this.lastChange = now;
    this.streak = 0;
    this.lastChangeWasProbe = false;
    this.probeWait = this.upHold;
    return this.current;
  }

  /**
   * One keyframe took `deliveredMs` from the relay forwarding it to the
   * controller's ack. `baselineMs` is the path's round trip without queuing
   * (the agent's reported baseline): a long path is slow without being
   * congested, so only the time above it counts. Returns the new level if it
   * changed, otherwise null.
   */
  onKeyframeDelivered(deliveredMs: number, now = Date.now(), baselineMs = 0): QualityLevel | null {
    if (!Number.isFinite(deliveredMs) || deliveredMs < 0) return null;
    const forwardedAt = now - deliveredMs;
    this.lastKeyframeAt = Math.max(this.lastKeyframeAt, forwardedAt);
    // Sent at the previous size or quality: says nothing about the current level.
    if (forwardedAt < this.lastChange) return null;
    const baseline = Number.isFinite(baselineMs) && baselineMs > 0 ? Math.min(baselineMs, MAX_BASELINE_MS) : 0;
    const cost = deliveredMs - baseline;
    const since = now - this.lastChange;
    if (cost > this.slowKeyframe) {
      this.streak = 0;
      if (this.level < LOWEST && since >= this.downHold) {
        // A quiet-screen probe that did not hold: wait longer before the next one.
        if (this.lastChangeWasProbe) this.probeWait = Math.min(MAX_PROBE_WAIT_MS, this.probeWait * 2);
        return this.change(+1, now, false);
      }
      return null;
    }
    if (cost < this.fastKeyframe) {
      this.streak += 1;
      if (this.lastChangeWasProbe) this.probeWait = this.upHold;
    } else {
      this.streak = 0;
    }
    if (this.streak >= this.fastNeeded && this.level > this.cap && since >= this.upHold) return this.change(-1, now, false);
    return null;
  }

  /** The relay forwarded a keyframe (the screen is changing a lot, or a resize). */
  noteKeyframe(now = Date.now()): void {
    this.lastKeyframeAt = Math.max(this.lastKeyframeAt, now);
  }

  /**
   * Called periodically. On a quiet screen no keyframes arrive to prove the
   * link recovered, so after a while try one level up; its resize keyframe is
   * then timed like any other. Returns the new level if it changed.
   */
  onQuiet(now = Date.now()): QualityLevel | null {
    if (this.level <= this.cap) return null;
    if (now - this.lastKeyframeAt < this.upHold || now - this.lastChange < this.probeWait) return null;
    return this.change(-1, now, true);
  }

  private change(step: number, now: number, probe: boolean): QualityLevel {
    this.level += step;
    this.lastChange = now;
    this.streak = 0;
    this.lastChangeWasProbe = probe;
    return this.current;
  }
}
