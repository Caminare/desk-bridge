import { frameRegion, parseFrame, type AgentFrameStats, type FrameRegion } from './frameProtocol';
import { H264StreamDecoder } from './h264Decoder';

/**
 * Client-side frame compositor. Each host gets an off-DOM canvas that always
 * holds the latest complete picture: v1 frames and keyframes replace it,
 * v2 delta frames paint only their changed tiles on top.
 *
 * Frames are applied strictly in arrival order. Tile decoding happens off the
 * main thread (createImageBitmap); only the cheap drawImage calls run on it.
 * The promise returned for each frame resolves once it has been drawn, which
 * is when the controller acknowledges it, so the agent's pacing reflects what
 * the phone can actually display.
 *
 * Zoom-aware streaming (T12): frames with a `region` header show only part of the monitor. They are
 * drawn into a separate detail canvas at full stream resolution, and also scaled down into the
 * whole-monitor picture so that stays current where you look. See docs/specs/zoom-region.md.
 *
 * H.264 video frames (T13, v4): decoded in order by one WebCodecs decoder per host and drawn over the whole
 * picture (or the detail canvas for a region). A video delta needs the IDR that started its run; after a
 * decode error the next video frame must be an IDR. See docs/specs/h264-video.md.
 */

export interface StreamStats {
  /** Frames drawn per second (last ~1s). */
  fps: number;
  /** Received bitrate, kbit/s (last ~1s). */
  kbpsIn: number;
  /** Average decode + draw time per frame, ms. */
  decodeMs: number;
  /** Frames currently waiting to be decoded/drawn. */
  queued: number;
  width: number;
  height: number;
  keyframes: number;
  /** Delta frames dropped because the picture was out of sync. */
  skipped: number;
  /** Most recent agent-side stats (v2 frames only). */
  agent?: AgentFrameStats;
  /** While a zoom region streams: its stream size and how much more detail it has than the whole picture. */
  detail?: { width: number; height: number; gain: number };
  /** Direct connection (T15): which path frames arrive on, for hosts that support it. */
  path?: 'direct' | 'relay';
  /** The latest frame's codec: 'JPEG', or the H.264 stream's `avc1.` string. */
  codec?: string;
}

export interface FrameResult {
  seq?: number;
  drawn: boolean;
}

type Listener = () => void;

const STATS_WINDOW_MS = 1000;
/** Widest whole-monitor picture started from region frames alone (no full frame seen yet). */
const PLACEHOLDER_MAX_WIDTH = 1152;
/** Video frames in a row that fail to decode before this browser stops asking for H.264 for the host. */
const VIDEO_FAILURE_LIMIT = 3;

const regionKey = (r: FrameRegion | null) => (r ? `${r.x},${r.y},${r.w},${r.h},${r.sw},${r.sh}` : 'full');

async function decodeBlob(blob: Blob): Promise<CanvasImageSource & { width: number; height: number; close?: () => void }> {
  if (typeof createImageBitmap === 'function') {
    return createImageBitmap(blob);
  }
  const url = URL.createObjectURL(blob);
  try {
    const img = new Image();
    img.src = url;
    await img.decode();
    return img;
  } finally {
    URL.revokeObjectURL(url);
  }
}

async function decodeUrl(src: string): Promise<HTMLImageElement> {
  const img = new Image();
  img.src = src;
  await img.decode();
  return img;
}

export class HostFrameCompositor {
  /** The whole-monitor picture. */
  readonly canvas: HTMLCanvasElement;
  private ctx: CanvasRenderingContext2D;
  /** The zoom region at stream resolution, valid while `region` is set. */
  readonly detailCanvas: HTMLCanvasElement;
  private detailCtx: CanvasRenderingContext2D;
  /** Part of the monitor the detail canvas shows, or null while the whole monitor streams. */
  region: FrameRegion | null = null;
  /** Direct connection (T15): set by the socket hook for hosts that support it; shown in the stats. */
  path: 'direct' | 'relay' | undefined = undefined;
  /** Which stream the synced picture belongs to (`full` or a region), so deltas land on the right canvas. */
  private stream = 'full';
  private queue: Promise<unknown> = Promise.resolve();
  private queued = 0;
  /** True once we hold a complete picture that deltas can be applied to. */
  private synced = false;
  /** Bumped when a keyframe is queued; older queued deltas can skip drawing. */
  private epoch = 0;
  private listeners = new Set<Listener>();
  private drawTimes: number[] = [];
  private byteLog: Array<[number, number]> = [];
  private decodeTotal = 0;
  private decodeCount = 0;
  private keyframes = 0;
  private skipped = 0;
  private lastAgentStats?: AgentFrameStats;
  private codec?: string;
  /** H.264 (T13): created on the first video frame. */
  private video: H264StreamDecoder | null = null;
  /** True while the decoder's reference picture is the last thing drawn, so a video delta may follow. */
  private videoSynced = false;
  private videoFailures = 0;
  private videoFailedReported = false;
  /** Draw counter, used to tell whether a snapshot is outdated. */
  version = 0;

  constructor(
    private readonly onResyncNeeded: () => void,
    /** Called once when H.264 frames keep failing to decode, so the controller can ask for JPEG instead. */
    private readonly onVideoFailed: () => void = () => {},
    private readonly createVideoDecoder: () => H264StreamDecoder = () => new H264StreamDecoder(),
  ) {
    this.canvas = document.createElement('canvas');
    this.canvas.width = 0;
    this.canvas.height = 0;
    const ctx = this.canvas.getContext('2d');
    if (!ctx) throw new Error('2D canvas unavailable');
    this.ctx = ctx;
    this.detailCanvas = document.createElement('canvas');
    this.detailCanvas.width = 0;
    this.detailCanvas.height = 0;
    const detailCtx = this.detailCanvas.getContext('2d');
    if (!detailCtx) throw new Error('2D canvas unavailable');
    this.detailCtx = detailCtx;
  }

  get hasImage(): boolean {
    return this.canvas.width > 0 && this.canvas.height > 0;
  }

  subscribe(listener: Listener): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  private notify() {
    this.version++;
    this.listeners.forEach((l) => l());
  }

  private enqueue<T>(job: () => Promise<T>): Promise<T> {
    this.queued++;
    const run = this.queue.then(job, job);
    this.queue = run.catch(() => undefined).finally(() => {
      this.queued--;
    });
    return run;
  }

  private recordDraw(start: number) {
    const now = performance.now();
    this.decodeTotal += now - start;
    this.decodeCount++;
    this.drawTimes.push(now);
  }

  private ensureSize(w: number, h: number) {
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
  }

  /** Applies a binary frame (v1, v2 or v4). */
  applyBinary(buf: ArrayBuffer): Promise<FrameResult> {
    const bytes = new Uint8Array(buf);
    const parsed = parseFrame(bytes);
    if (!parsed) return Promise.resolve({ drawn: false });
    this.byteLog.push([performance.now(), bytes.length]);
    if (parsed.header.stats) this.lastAgentStats = parsed.header.stats;
    this.codec = parsed.version === 4 ? parsed.header.codec : 'JPEG';
    const seq = parsed.header.seq;
    const region = parsed.version !== 1 ? frameRegion(parsed.header) : null;
    const key = regionKey(region);
    if (parsed.isKey) this.epoch++;
    const myEpoch = this.epoch;

    return this.enqueue(async () => {
      const start = performance.now();
      if (!parsed.isKey) {
        // A delta on top of the wrong picture would leave garbage on screen.
        if (!this.synced) {
          this.skipped++;
          return { seq, drawn: false };
        }
        // A newer keyframe is already queued and will repaint everything.
        if (myEpoch !== this.epoch) {
          this.skipped++;
          return { seq, drawn: false };
        }
        // A delta of another stream (the zoom region changed): wait for that stream's keyframe.
        if (key !== this.stream) {
          this.skipped++;
          return { seq, drawn: false };
        }
      }

      if (parsed.version === 4) return this.drawVideo(parsed.tiles[0], bytes, parsed.header, region, parsed.isKey, key, seq, start);

      try {
        const images = await Promise.all(
          parsed.tiles.map((t) => decodeBlob(new Blob([bytes.subarray(t.offset, t.offset + t.length)], { type: 'image/jpeg' }))),
        );
        if (parsed.version === 1) {
          const img = images[0];
          this.ensureSize(img.width, img.height);
          this.ctx.drawImage(img, 0, 0);
        } else if (region) {
          this.drawRegion(region, parsed.header.w!, parsed.header.h!, parsed.tiles, images, parsed.isKey);
        } else {
          this.ensureSize(parsed.header.w!, parsed.header.h!);
          parsed.tiles.forEach((t, i) => this.ctx.drawImage(images[i], t.x, t.y, t.w, t.h));
        }
        images.forEach((img) => img.close?.());
        // The video decoder's reference no longer matches the picture: the next video frame must be an IDR.
        this.videoSynced = false;
        if (parsed.isKey) {
          this.synced = true;
          this.stream = key;
          this.region = region;
          this.keyframes++;
        }
        this.recordDraw(start);
        this.notify();
        return { seq, drawn: true };
      } catch {
        // Undecodable frame: the picture can no longer be trusted until the next keyframe.
        this.synced = false;
        this.onResyncNeeded();
        return { seq, drawn: false };
      }
    });
  }

  /** Decodes and draws one H.264 frame (inside the queue, after the shared delta checks). */
  private async drawVideo(
    tile: { offset: number; length: number },
    bytes: Uint8Array,
    header: { w?: number; h?: number; codec?: string },
    region: FrameRegion | null,
    isKey: boolean,
    key: string,
    seq: number | undefined,
    start: number,
  ): Promise<FrameResult> {
    if (!isKey && !this.videoSynced) {
      // A video delta whose IDR was not drawn here: it can only be decoded against the wrong picture.
      this.skipped++;
      this.synced = false;
      this.onResyncNeeded();
      return { seq, drawn: false };
    }
    const w = header.w!;
    const h = header.h!;
    try {
      this.video ??= this.createVideoDecoder();
      const picture = await this.video.decode(bytes.subarray(tile.offset, tile.offset + tile.length), isKey, header.codec!, w, h);
      try {
        const source = picture as unknown as CanvasImageSource;
        if (region) {
          this.drawRegion(region, w, h, [{ x: 0, y: 0, w, h }], [source], true);
        } else {
          this.ensureSize(w, h);
          this.ctx.drawImage(source, 0, 0, w, h);
        }
      } finally {
        picture.close();
      }
      this.videoSynced = true;
      this.videoFailures = 0;
      if (isKey) {
        this.synced = true;
        this.stream = key;
        this.region = region;
        this.keyframes++;
      }
      this.recordDraw(start);
      this.notify();
      return { seq, drawn: true };
    } catch {
      this.video?.reset();
      this.videoSynced = false;
      this.synced = false;
      this.videoFailures++;
      if (this.videoFailures >= VIDEO_FAILURE_LIMIT && !this.videoFailedReported) {
        this.videoFailedReported = true;
        this.onVideoFailed();
      }
      this.onResyncNeeded();
      return { seq, drawn: false };
    }
  }

  /**
   * Draws a region frame's tiles into the detail canvas, then the changed part of the detail canvas,
   * scaled, into the whole-monitor picture.
   */
  private drawRegion(
    region: FrameRegion,
    w: number,
    h: number,
    tiles: Array<{ x: number; y: number; w: number; h: number }>,
    images: CanvasImageSource[],
    isKey: boolean,
  ) {
    if (this.detailCanvas.width !== w || this.detailCanvas.height !== h) {
      this.detailCanvas.width = w;
      this.detailCanvas.height = h;
    }
    tiles.forEach((t, i) => this.detailCtx.drawImage(images[i], t.x, t.y, t.w, t.h));

    // The whole-monitor picture keeps its size; without one yet, start black at the monitor's shape.
    const sameShape = this.hasImage && Math.abs(this.canvas.width / this.canvas.height - region.sw / region.sh) < 0.02;
    if (!sameShape) {
      const scale = Math.min(1, PLACEHOLDER_MAX_WIDTH / region.sw);
      this.ensureSize(Math.max(1, Math.round(region.sw * scale)), Math.max(1, Math.round(region.sh * scale)));
      this.ctx.fillStyle = '#000';
      this.ctx.fillRect(0, 0, this.canvas.width, this.canvas.height);
    }
    const sx = this.canvas.width / region.sw;
    const sy = this.canvas.height / region.sh;
    const ox = region.x * sx;
    const oy = region.y * sy;
    const kx = (region.w * sx) / w;
    const ky = (region.h * sy) / h;
    const parts = isKey ? [{ x: 0, y: 0, w, h }] : tiles;
    for (const t of parts) {
      this.ctx.drawImage(this.detailCanvas, t.x, t.y, t.w, t.h, ox + t.x * kx, oy + t.y * ky, t.w * kx, t.h * ky);
    }
  }

  /** Applies a complete image given as a URL (browser host JSON frames, cached frames). */
  applyImageUrl(src: string): Promise<FrameResult> {
    this.epoch++;
    return this.enqueue(async () => {
      const start = performance.now();
      try {
        const img = await decodeUrl(src);
        this.ensureSize(img.naturalWidth, img.naturalHeight);
        this.ctx.drawImage(img, 0, 0);
        this.synced = true;
        this.stream = 'full';
        this.region = null;
        this.keyframes++;
        this.recordDraw(start);
        this.notify();
        return { drawn: true };
      } catch {
        return { drawn: false };
      }
    });
  }

  stats(): StreamStats {
    const now = performance.now();
    const cutoff = now - STATS_WINDOW_MS;
    this.drawTimes = this.drawTimes.filter((t) => t > cutoff);
    this.byteLog = this.byteLog.filter(([t]) => t > cutoff);
    const bytes = this.byteLog.reduce((n, [, b]) => n + b, 0);
    const decodeMs = this.decodeCount ? this.decodeTotal / this.decodeCount : 0;
    // Keep the average recent.
    if (this.decodeCount > 60) {
      this.decodeTotal = decodeMs * 30;
      this.decodeCount = 30;
    }
    return {
      fps: this.drawTimes.length,
      kbpsIn: Math.round((bytes * 8) / STATS_WINDOW_MS),
      decodeMs: Math.round(decodeMs * 10) / 10,
      queued: this.queued,
      width: this.canvas.width,
      height: this.canvas.height,
      keyframes: this.keyframes,
      skipped: this.skipped,
      agent: this.lastAgentStats,
      detail: this.detailStats(),
      path: this.path,
      codec: this.codec,
    };
  }

  private detailStats(): StreamStats['detail'] {
    const r = this.region;
    if (!r || !this.hasImage) return undefined;
    const detailScale = this.detailCanvas.width / r.w;
    const fullScale = this.canvas.width / r.sw;
    return {
      width: this.detailCanvas.width,
      height: this.detailCanvas.height,
      gain: Math.round((detailScale / fullScale) * 10) / 10,
    };
  }

  /** Current picture as a Blob (for thumbnails). */
  toBlob(quality = 0.7): Promise<Blob | null> {
    if (!this.hasImage) return Promise.resolve(null);
    return new Promise((resolve) => this.canvas.toBlob(resolve, 'image/jpeg', quality));
  }
}

/** One compositor per host, created on demand. */
export class FrameStore {
  private compositors = new Map<string, HostFrameCompositor>();

  constructor(
    private readonly onResyncNeeded: (hostId: string) => void,
    private readonly onVideoFailed: (hostId: string) => void = () => {},
  ) {}

  get(hostId: string): HostFrameCompositor {
    let c = this.compositors.get(hostId);
    if (!c) {
      c = new HostFrameCompositor(
        () => this.onResyncNeeded(hostId),
        () => this.onVideoFailed(hostId),
      );
      this.compositors.set(hostId, c);
    }
    return c;
  }

  peek(hostId: string): HostFrameCompositor | undefined {
    return this.compositors.get(hostId);
  }

  entries(): Array<[string, HostFrameCompositor]> {
    return Array.from(this.compositors.entries());
  }
}
