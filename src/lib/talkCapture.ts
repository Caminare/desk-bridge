/**
 * Browser side of Talk (A2): captures the microphone with an AudioWorklet, encodes Opus with WebCodecs
 * `AudioEncoder` and hands each packet to `onPacket`. Spec: docs/specs/talk-audio.md.
 */
import { AUDIO_SAMPLE_RATE, encodeAudioPacket } from './audioProtocol';
import { TALK_DEFAULTS } from './talkConfig';

export type TalkSupport = { ok: true } | { ok: false; reason: string };

export interface TalkStats {
  /** Packets handed to the network. */
  sent: number;
  /** Packets dropped before sending (backed-up socket or encoder). */
  dropped: number;
}

const UINT32_LIMIT = 2 ** 32;

/** Numbers each Opus packet and wraps it in the DeskBridge audio envelope (mono, 48 kHz). */
export class TalkPacketizer {
  private seq = 0;
  private sentCount = 0;
  private droppedCount = 0;

  constructor(private readonly frameMs: number = TALK_DEFAULTS.frameMs) {}

  /** Builds the next packet for `hostId`. The sequence number advances whether or not the packet is sent. */
  next(hostId: string, opus: Uint8Array): Uint8Array<ArrayBuffer> {
    const packet = encodeAudioPacket({ hostId, seq: this.seq, sr: AUDIO_SAMPLE_RATE, ch: 1, dur: this.frameMs }, opus) as Uint8Array<ArrayBuffer>;
    this.seq = (this.seq + 1) % UINT32_LIMIT;
    return packet;
  }

  /** Records whether the last packet went out. */
  count(sent: boolean): void {
    if (sent) this.sentCount++;
    else this.droppedCount++;
  }

  stats(): TalkStats {
    return { sent: this.sentCount, dropped: this.droppedCount };
  }
}

function encoderConfig(): AudioEncoderConfig {
  // `application` is newer than the TypeScript DOM types; browsers that do not know it ignore it.
  return {
    codec: 'opus',
    sampleRate: AUDIO_SAMPLE_RATE,
    numberOfChannels: 1,
    bitrate: TALK_DEFAULTS.bitrate,
    opus: { frameDuration: TALK_DEFAULTS.frameMs * 1000, application: TALK_DEFAULTS.application },
  } as AudioEncoderConfig;
}

let supportCheck: Promise<TalkSupport> | null = null;

/** Whether this browser can capture and encode Talk audio. Checked once per page. */
export function checkTalkSupport(): Promise<TalkSupport> {
  supportCheck ??= (async (): Promise<TalkSupport> => {
    if (typeof navigator === 'undefined' || !navigator.mediaDevices?.getUserMedia) return { ok: false, reason: 'No microphone access' };
    if (typeof AudioContext === 'undefined' || typeof AudioWorkletNode === 'undefined') return { ok: false, reason: 'No Web Audio' };
    if (typeof AudioEncoder === 'undefined' || typeof AudioData === 'undefined') return { ok: false, reason: 'Browser too old' };
    try {
      const { supported } = await AudioEncoder.isConfigSupported(encoderConfig());
      return supported ? { ok: true } : { ok: false, reason: 'No Opus encoder' };
    } catch {
      return { ok: false, reason: 'No Opus encoder' };
    }
  })();
  return supportCheck;
}

/** Cuts the microphone into frames of `frameSamples` and posts each one (transferred) to the main thread. */
const WORKLET_SOURCE = `
class DeskBridgeTalk extends AudioWorkletProcessor {
  constructor(options) {
    super();
    this.size = options.processorOptions.frameSamples;
    this.frame = new Float32Array(this.size);
    this.filled = 0;
  }
  process(inputs) {
    const input = inputs[0];
    const ch = input && input[0];
    if (!ch) return true;
    let i = 0;
    while (i < ch.length) {
      const n = Math.min(ch.length - i, this.size - this.filled);
      this.frame.set(ch.subarray(i, i + n), this.filled);
      this.filled += n;
      i += n;
      if (this.filled === this.size) {
        this.port.postMessage(this.frame, [this.frame.buffer]);
        this.frame = new Float32Array(this.size);
        this.filled = 0;
      }
    }
    return true;
  }
}
registerProcessor('deskbridge-talk', DeskBridgeTalk);
`;

/**
 * Creates and resumes a 48 kHz AudioContext for the microphone. Call it synchronously inside the tap's
 * event handler: iOS only lets a context start from a user gesture.
 */
export function createTalkContext(): AudioContext {
  const ctx = new AudioContext({ sampleRate: AUDIO_SAMPLE_RATE, latencyHint: 'interactive' });
  void ctx.resume().catch(() => undefined);
  return ctx;
}

export interface TalkCaptureHandlers {
  /** One encoded Opus packet (20 ms of speech). */
  packet(opus: Uint8Array): void;
  /** The capture stopped on its own (microphone revoked or unplugged, encoder error). Called at most once. */
  ended(reason: string): void;
}

export class TalkCapture {
  private stream: MediaStream | null = null;
  private source: MediaStreamAudioSourceNode | null = null;
  private node: AudioWorkletNode | null = null;
  private mute: GainNode | null = null;
  private encoder: AudioEncoder | null = null;
  private timestampUs = 0;
  private closed = false;
  private droppedFrames = 0;

  constructor(
    private readonly ctx: AudioContext,
    private readonly handlers: TalkCaptureHandlers,
  ) {}

  /** Frames the encoder could not take (counted in the stats as dropped packets). */
  get dropped(): number {
    return this.droppedFrames;
  }

  /** Asks for the microphone and starts encoding. Rejects with a short, user-facing reason. */
  async start(): Promise<void> {
    if (this.ctx.sampleRate !== AUDIO_SAMPLE_RATE) throw new Error('Unsupported sample rate');
    let stream: MediaStream;
    try {
      stream = await navigator.mediaDevices.getUserMedia({
        audio: {
          channelCount: 1,
          echoCancellation: TALK_DEFAULTS.echoCancellation,
          noiseSuppression: TALK_DEFAULTS.noiseSuppression,
          autoGainControl: TALK_DEFAULTS.autoGainControl,
        },
      });
    } catch (err) {
      throw new Error((err as DOMException)?.name === 'NotAllowedError' ? 'Microphone blocked' : 'No microphone');
    }
    if (this.closed) {
      stream.getTracks().forEach((t) => t.stop());
      return;
    }
    this.stream = stream;
    for (const track of stream.getAudioTracks()) track.addEventListener('ended', () => this.fail('Microphone stopped'));

    const url = URL.createObjectURL(new Blob([WORKLET_SOURCE], { type: 'text/javascript' }));
    try {
      await this.ctx.audioWorklet.addModule(url);
    } finally {
      URL.revokeObjectURL(url);
    }
    if (this.closed) return;

    const encoder = new AudioEncoder({
      output: (chunk) => {
        if (this.closed) return;
        const bytes = new Uint8Array(chunk.byteLength);
        chunk.copyTo(bytes);
        if (bytes.length > 0) this.handlers.packet(bytes);
      },
      error: () => this.fail('Encoder failed'),
    });
    encoder.configure(encoderConfig());
    this.encoder = encoder;

    const frameSamples = (AUDIO_SAMPLE_RATE * TALK_DEFAULTS.frameMs) / 1000;
    const node = new AudioWorkletNode(this.ctx, 'deskbridge-talk', {
      numberOfInputs: 1,
      numberOfOutputs: 1,
      channelCount: 1,
      channelCountMode: 'explicit',
      processorOptions: { frameSamples },
    });
    node.port.onmessage = (evt: MessageEvent<Float32Array<ArrayBuffer>>) => this.encode(evt.data);
    this.node = node;
    this.source = this.ctx.createMediaStreamSource(stream);
    // Some browsers only run a worklet that reaches the destination; a muted gain keeps the speaker silent.
    this.mute = this.ctx.createGain();
    this.mute.gain.value = 0;
    this.source.connect(node);
    node.connect(this.mute);
    this.mute.connect(this.ctx.destination);
  }

  private encode(samples: Float32Array<ArrayBuffer>): void {
    const encoder = this.encoder;
    if (this.closed || !encoder || encoder.state !== 'configured') return;
    const frameUs = (samples.length / AUDIO_SAMPLE_RATE) * 1_000_000;
    const timestamp = this.timestampUs;
    this.timestampUs += frameUs;
    if (encoder.encodeQueueSize > TALK_DEFAULTS.maxEncodeQueue) {
      this.droppedFrames++;
      return;
    }
    const data = new AudioData({
      format: 'f32-planar',
      sampleRate: AUDIO_SAMPLE_RATE,
      numberOfFrames: samples.length,
      numberOfChannels: 1,
      timestamp,
      data: samples,
    });
    try {
      encoder.encode(data);
    } finally {
      data.close();
    }
  }

  private fail(reason: string): void {
    if (this.closed) return;
    this.close();
    this.handlers.ended(reason);
  }

  /** Releases the microphone and the context. Safe to call more than once. */
  close(): void {
    if (this.closed) return;
    this.closed = true;
    if (this.node) this.node.port.onmessage = null;
    for (const n of [this.source, this.node, this.mute]) {
      try {
        n?.disconnect();
      } catch {
        /* already disconnected */
      }
    }
    this.stream?.getTracks().forEach((t) => t.stop());
    try {
      if (this.encoder && this.encoder.state !== 'closed') this.encoder.close();
    } catch {
      /* already closed */
    }
    void this.ctx.close().catch(() => undefined);
    this.stream = this.source = this.node = this.mute = null;
    this.encoder = null;
  }
}
