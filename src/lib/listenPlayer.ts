/**
 * Browser side of Listen: decodes the host's Opus packets with WebCodecs `AudioDecoder` and plays them
 * on an `AudioContext`, timed by the `JitterBuffer` in `audioPlayback.ts` (the logic lives there so it
 * can be unit-tested; this file only glues it to WebAudio).
 */
import { AUDIO_SAMPLE_RATE, type ParsedAudioPacket } from './audioProtocol';
import { JitterBuffer, chunkTimestampUs, type ListenStats } from './audioPlayback';

/** Where the socket hook hands audio packets for the host being listened to. */
export interface AudioSink {
  hostId: string;
  push(packet: ParsedAudioPacket, bytes: Uint8Array): void;
}

export type ListenSupport = { ok: true } | { ok: false; reason: string };

/** Packets waiting in the decoder beyond this are dropped: the decoder cannot keep up. */
const MAX_DECODE_QUEUE = 25;

let supportCheck: Promise<ListenSupport> | null = null;

/** Whether this browser can play Listen audio (WebCodecs Opus at 48 kHz stereo). Checked once per page. */
export function checkListenSupport(): Promise<ListenSupport> {
  supportCheck ??= (async (): Promise<ListenSupport> => {
    if (typeof AudioContext === 'undefined') return { ok: false, reason: 'No Web Audio' };
    if (typeof AudioDecoder === 'undefined' || typeof EncodedAudioChunk === 'undefined') {
      return { ok: false, reason: 'Browser too old' };
    }
    try {
      const { supported } = await AudioDecoder.isConfigSupported({
        codec: 'opus',
        sampleRate: AUDIO_SAMPLE_RATE,
        numberOfChannels: 2,
      });
      return supported ? { ok: true } : { ok: false, reason: 'No Opus decoder' };
    } catch {
      return { ok: false, reason: 'No Opus decoder' };
    }
  })();
  return supportCheck;
}

/**
 * Creates and resumes the AudioContext. Call it synchronously inside the tap's event handler: iOS only
 * lets a context start from a user gesture.
 */
export function createListenContext(): AudioContext {
  // Safari 17+: play like media, so the ring/silent switch does not mute Listen.
  const session = (navigator as Navigator & { audioSession?: { type: string } }).audioSession;
  if (session) {
    try {
      session.type = 'playback';
    } catch {
      // not supported: Web Audio follows the silent switch
    }
  }
  const ctx = new AudioContext({ latencyHint: 'interactive' });
  void ctx.resume().catch(() => undefined);
  return ctx;
}

export class ListenPlayer {
  private decoder: AudioDecoder | null = null;
  private decoderChannels = 0;
  private lastDurMs = 20;
  private readonly jitter = new JitterBuffer();
  private readonly output: GainNode;
  private readonly sources = new Set<AudioBufferSourceNode>();
  private decodeErrors = 0;
  private closed = false;

  constructor(private readonly ctx: AudioContext) {
    this.output = ctx.createGain();
    this.output.connect(ctx.destination);
    // Suspended or interrupted (e.g. a phone call on iOS): the timeline stops, so start over afterwards.
    ctx.addEventListener('statechange', () => {
      if (ctx.state !== 'running') this.flush();
    });
  }

  get running(): boolean {
    return !this.closed && this.ctx.state === 'running';
  }

  push(packet: ParsedAudioPacket, bytes: Uint8Array): void {
    if (!this.running) return;
    const { seq, ch, dur, sr } = packet.header;
    const decoder = this.ensureDecoder(ch, sr);
    if (!decoder || decoder.decodeQueueSize > MAX_DECODE_QUEUE) return;
    this.lastDurMs = dur;
    try {
      decoder.decode(
        new EncodedAudioChunk({
          type: 'key',
          timestamp: chunkTimestampUs(seq, dur),
          duration: Math.round(dur * 1000),
          data: bytes.subarray(packet.payloadOffset),
        }),
      );
    } catch {
      this.decodeErrors++;
      this.closeDecoder();
    }
  }

  private ensureDecoder(channels: number, sampleRate: number): AudioDecoder | null {
    if (this.decoder && this.decoder.state !== 'closed' && this.decoderChannels === channels) return this.decoder;
    this.closeDecoder();
    try {
      const decoder = new AudioDecoder({
        output: (data) => this.onDecoded(data),
        error: () => {
          this.decodeErrors++;
          if (this.decoder === decoder) this.decoder = null;
        },
      });
      decoder.configure({ codec: 'opus', sampleRate, numberOfChannels: channels });
      this.decoder = decoder;
      this.decoderChannels = channels;
      return decoder;
    } catch {
      this.decodeErrors++;
      return null;
    }
  }

  private closeDecoder() {
    const decoder = this.decoder;
    this.decoder = null;
    if (decoder && decoder.state !== 'closed') {
      try {
        decoder.close();
      } catch {
        // already closed
      }
    }
  }

  private onDecoded(data: AudioData) {
    try {
      if (!this.running || data.numberOfFrames === 0) return;
      // The chunk timestamp is seq * dur; rounding tolerates a decoder that nudges timestamps.
      const seq = Math.round(data.timestamp / (this.lastDurMs * 1000)) >>> 0;
      const buffer = this.ctx.createBuffer(data.numberOfChannels, data.numberOfFrames, data.sampleRate);
      const plane = new Float32Array(data.numberOfFrames);
      for (let c = 0; c < data.numberOfChannels; c++) {
        data.copyTo(plane, { planeIndex: c, format: 'f32-planar' });
        buffer.copyToChannel(plane, c);
      }
      const result = this.jitter.schedule(seq, buffer.duration * 1000, this.ctx.currentTime * 1000);
      if (result.action !== 'play') return;
      const source = this.ctx.createBufferSource();
      source.buffer = buffer;
      source.connect(this.output);
      source.onended = () => {
        this.sources.delete(source);
        source.disconnect();
      };
      source.start(result.at / 1000);
      this.sources.add(source);
    } catch {
      this.decodeErrors++;
    } finally {
      data.close();
    }
  }

  /** Stops everything scheduled and forgets the timeline. */
  private flush() {
    for (const source of this.sources) {
      try {
        source.stop();
      } catch {
        // not started yet or already stopped
      }
      source.disconnect();
    }
    this.sources.clear();
    this.jitter.reset();
    // Drop whatever is still being decoded; the next packet configures a fresh decoder.
    this.closeDecoder();
  }

  /** Page hidden: silence and pause the context (packets stop because Listen is turned off). */
  suspend(): void {
    this.flush();
    void this.ctx.suspend().catch(() => undefined);
  }

  /** Page visible again. Resolves false when the browser keeps the context suspended (iOS may want a new tap). */
  async resume(): Promise<boolean> {
    if (this.closed) return false;
    try {
      await this.ctx.resume();
    } catch {
      return false;
    }
    return this.running;
  }

  stats(): ListenStats {
    const now = this.ctx.currentTime * 1000;
    const out = this.ctx.outputLatency || this.ctx.baseLatency;
    return {
      ...this.jitter.stats(now),
      outputMs: out ? out * 1000 : undefined,
      decodeErrors: this.decodeErrors,
    };
  }

  close(): void {
    if (this.closed) return;
    this.flush();
    this.closed = true;
    this.closeDecoder();
    this.output.disconnect();
    void this.ctx.close().catch(() => undefined);
  }
}
