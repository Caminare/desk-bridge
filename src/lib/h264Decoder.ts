/**
 * H.264 video frames (T13), controller side: one WebCodecs VideoDecoder per host, fed one Annex B access unit
 * at a time in arrival order. Spec: docs/specs/h264-video.md.
 */

/** The codec the capability check asks about: Constrained Baseline, level 5.1 (enough for 4K at 30 fps). */
export const H264_PROBE_CODEC = 'avc1.42E033';
/** A frame whose picture has not come out by then counts as a decode error (the stream is resynced). */
export const H264_OUTPUT_TIMEOUT_MS = 1500;

/** A decoded picture: a WebCodecs VideoFrame, or a stand-in in tests. The caller must close it. */
export interface DecodedPicture {
  readonly displayWidth: number;
  readonly displayHeight: number;
  close(): void;
}

/** The parts of WebCodecs' VideoDecoder this module uses, so tests can pass a fake. */
export interface VideoDecoderLike {
  readonly state: string;
  configure(config: VideoDecoderConfig): void;
  decode(chunk: EncodedVideoChunk): void;
  close(): void;
}

export interface VideoDecoderFactory {
  createDecoder(init: { output: (frame: DecodedPicture) => void; error: (e: Error) => void }): VideoDecoderLike;
  createChunk(init: { type: 'key' | 'delta'; timestamp: number; data: Uint8Array }): EncodedVideoChunk;
}

const webCodecs: VideoDecoderFactory = {
  createDecoder: (init) => new VideoDecoder(init as VideoDecoderInit),
  createChunk: (init) => new EncodedVideoChunk(init),
};

/**
 * Whether this browser can decode the H.264 stream the agent sends. Resolves false without WebCodecs or
 * when the check throws (some browsers reject unknown config fields).
 */
export async function canDecodeH264(): Promise<boolean> {
  if (typeof VideoDecoder === 'undefined' || typeof EncodedVideoChunk === 'undefined') return false;
  try {
    const result = await VideoDecoder.isConfigSupported({ codec: H264_PROBE_CODEC, optimizeForLatency: true });
    return result.supported === true;
  } catch {
    return false;
  }
}

interface Pending {
  timestamp: number;
  resolve: (frame: DecodedPicture) => void;
  reject: (e: Error) => void;
  timer: ReturnType<typeof setTimeout>;
}

export class H264StreamDecoder {
  private decoder: VideoDecoderLike | null = null;
  private config = '';
  private pending: Pending[] = [];
  private nextTimestamp = 0;

  constructor(
    private readonly factory: VideoDecoderFactory = webCodecs,
    private readonly outputTimeoutMs = H264_OUTPUT_TIMEOUT_MS,
  ) {}

  /** True while a decoder holds a reference picture that a delta can be decoded against. */
  get ready(): boolean {
    return this.decoder !== null && this.decoder.state === 'configured';
  }

  /**
   * Decodes one access unit and resolves with its picture. An IDR (`key`) (re)configures the decoder when
   * the codec or size changed; a delta needs an earlier IDR. Rejects on a decode error, after which the next
   * frame must be an IDR.
   */
  decode(data: Uint8Array, key: boolean, codec: string, width: number, height: number): Promise<DecodedPicture> {
    try {
      if (key) this.configure(codec, width, height);
    } catch (e) {
      const error = asError(e);
      this.fail(error);
      return Promise.reject(error);
    }
    if (!this.ready) return Promise.reject(new Error('no reference picture'));
    const timestamp = this.nextTimestamp;
    this.nextTimestamp += 33_333;
    const result = new Promise<DecodedPicture>((resolve, reject) => {
      const timer = setTimeout(() => this.fail(new Error('decoder output timed out')), this.outputTimeoutMs);
      this.pending.push({ timestamp, resolve, reject, timer });
    });
    try {
      this.decoder!.decode(this.factory.createChunk({ type: key ? 'key' : 'delta', timestamp, data }));
    } catch (e) {
      this.fail(asError(e));
    }
    return result;
  }

  /** Drops the decoder; the next frame must be an IDR. */
  reset(): void {
    this.fail(new Error('decoder reset'));
  }

  private configure(codec: string, width: number, height: number) {
    const config = `${codec}/${width}x${height}`;
    if (this.decoder && this.decoder.state === 'configured' && this.config === config) return;
    this.closeDecoder();
    const decoder = this.factory.createDecoder({
      output: (frame) => this.onOutput(decoder, frame),
      error: (e) => {
        if (this.decoder === decoder) this.fail(e);
      },
    });
    decoder.configure({ codec, codedWidth: width, codedHeight: height, optimizeForLatency: true });
    this.decoder = decoder;
    this.config = config;
  }

  private onOutput(decoder: VideoDecoderLike, frame: DecodedPicture) {
    const next = this.decoder === decoder ? this.pending.shift() : undefined;
    if (!next) {
      frame.close();
      return;
    }
    clearTimeout(next.timer);
    next.resolve(frame);
  }

  private fail(error: Error) {
    this.closeDecoder();
    const pending = this.pending;
    this.pending = [];
    for (const p of pending) {
      clearTimeout(p.timer);
      p.reject(error);
    }
  }

  private closeDecoder() {
    const decoder = this.decoder;
    this.decoder = null;
    this.config = '';
    if (decoder && decoder.state !== 'closed') {
      try {
        decoder.close();
      } catch {
        /* already closed */
      }
    }
  }
}

function asError(e: unknown): Error {
  return e instanceof Error ? e : new Error(String(e));
}
