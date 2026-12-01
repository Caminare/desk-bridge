/**
 * Direct connection (T15), controller side: one WebRTC data channel to the paired host's agent, signalled
 * through the relay. The controller offers; the agent answers. Spec: docs/specs/direct-connection.md.
 */
import type { DirectIceServer } from '../types/deskbridge';
import { DIRECT_BINARY, DIRECT_JSON, DirectReassembler, chunkDirectMessage } from './directFraming';

export const DIRECT_CHANNEL_LABEL = 'deskbridge';
/** Give up on an attempt whose channel has not opened by then (the agent uses the same limit). */
export const DIRECT_OPEN_TIMEOUT_MS = 15_000;
const RETRY_BASE_MS = 30_000;
const RETRY_MAX_MS = 300_000;

export type DirectSignalOut = { id: string; kind: 'offer' | 'candidate' | 'close'; sdp?: string; candidate?: string; mid?: string };
export type DirectSignalIn = { id: string; kind: 'answer' | 'candidate' | 'close'; sdp?: string; candidate?: string; mid?: string };

export interface DirectLinkHandlers {
  /** Send this to the relay as `client:rtc` (with the host id). */
  signal(signal: DirectSignalOut): void;
  open(): void;
  /** Called once, whether or not the channel ever opened. */
  closed(reason: string, wasOpen: boolean): void;
  binary(data: ArrayBuffer): void;
  json(event: string, payload: unknown): void;
}

/** The parts of RTCPeerConnection the link uses, so tests can pass a fake. */
export type PeerConnectionFactory = (config: RTCConfiguration) => RTCPeerConnection;

/** Delay before the next attempt after `failures` attempts in a row did not connect (30 s, doubling to 5 min). */
export function directRetryDelayMs(failures: number): number {
  return Math.min(RETRY_MAX_MS, RETRY_BASE_MS * 2 ** Math.max(0, failures - 1));
}

/** Whether this browser can make a direct connection at all. */
export function canUseDirect(): boolean {
  return typeof RTCPeerConnection !== 'undefined';
}

export class DirectLink {
  readonly id: string;
  private state: 'idle' | 'connecting' | 'open' | 'closed' = 'idle';
  private pc: RTCPeerConnection | null = null;
  private channel: RTCDataChannel | null = null;
  private remoteSet = false;
  private pendingCandidates: { candidate: string; mid?: string }[] = [];
  private readonly reassembler = new DirectReassembler();
  private timer: ReturnType<typeof setTimeout> | null = null;
  private readonly encoder = new TextEncoder();
  private readonly decoder = new TextDecoder();

  constructor(
    readonly hostId: string,
    private readonly iceServers: DirectIceServer[],
    private readonly handlers: DirectLinkHandlers,
    private readonly createPeer: PeerConnectionFactory = (config) => new RTCPeerConnection(config),
    private readonly openTimeoutMs = DIRECT_OPEN_TIMEOUT_MS,
  ) {
    this.id = makeId();
  }

  get isOpen(): boolean {
    return this.state === 'open';
  }

  get isClosed(): boolean {
    return this.state === 'closed';
  }

  /** Creates the peer connection and data channel and sends the offer. */
  async start(): Promise<void> {
    if (this.state !== 'idle') return;
    this.state = 'connecting';
    this.timer = setTimeout(() => this.close('timed out'), this.openTimeoutMs);
    try {
      const pc = this.createPeer({ iceServers: this.iceServers.map((s) => ({ ...s })) });
      this.pc = pc;
      const channel = pc.createDataChannel(DIRECT_CHANNEL_LABEL, { ordered: true });
      this.channel = channel;
      channel.binaryType = 'arraybuffer';
      channel.onopen = () => {
        if (this.state !== 'connecting') return;
        this.state = 'open';
        this.clearTimer();
        this.handlers.open();
      };
      channel.onclose = () => this.close('channel closed', false);
      channel.onerror = () => this.close('channel error', false);
      channel.onmessage = (evt) => this.onMessage(evt.data);
      pc.onicecandidate = (evt) => {
        if (this.state === 'closed') return;
        // A null candidate ends gathering; the agent learns the rest from connectivity checks.
        if (evt.candidate && evt.candidate.candidate) {
          this.handlers.signal({ id: this.id, kind: 'candidate', candidate: evt.candidate.candidate, mid: evt.candidate.sdpMid ?? undefined });
        }
      };
      pc.onconnectionstatechange = () => {
        if (pc.connectionState === 'failed' || pc.connectionState === 'closed') this.close(`connection ${pc.connectionState}`, false);
      };
      const offer = await pc.createOffer();
      await pc.setLocalDescription(offer);
      if (this.isClosed) return;
      const sdp = pc.localDescription?.sdp ?? offer.sdp;
      if (!sdp) throw new Error('no offer');
      this.handlers.signal({ id: this.id, kind: 'offer', sdp });
    } catch {
      this.close('could not create offer');
    }
  }

  /** A `client:rtc` from the relay for this host. */
  async handleSignal(signal: DirectSignalIn): Promise<void> {
    if (signal.id !== this.id || this.state === 'closed' || this.state === 'idle' || !this.pc) return;
    try {
      if (signal.kind === 'close') {
        this.close('agent declined', false);
      } else if (signal.kind === 'answer' && signal.sdp && !this.remoteSet) {
        await this.pc.setRemoteDescription({ type: 'answer', sdp: signal.sdp });
        this.remoteSet = true;
        const queued = this.pendingCandidates;
        this.pendingCandidates = [];
        for (const c of queued) await this.addCandidate(c.candidate, c.mid);
      } else if (signal.kind === 'candidate' && signal.candidate) {
        if (this.remoteSet) await this.addCandidate(signal.candidate, signal.mid);
        else this.pendingCandidates.push({ candidate: signal.candidate, mid: signal.mid });
      }
    } catch {
      this.close('bad answer');
    }
  }

  /** Sends `{ event, payload }` to the agent; false when the channel is not open. */
  sendJson(event: string, payload: unknown): boolean {
    const channel = this.channel;
    if (this.state !== 'open' || !channel || channel.readyState !== 'open') return false;
    try {
      const bytes = this.encoder.encode(JSON.stringify({ event, payload }));
      for (const chunk of chunkDirectMessage(DIRECT_JSON, bytes)) channel.send(chunk);
      return true;
    } catch {
      this.close('send failed', false);
      return false;
    }
  }

  /**
   * Sends a binary DeskBridge message (a Talk audio packet) to the agent. False when the channel is not
   * open or already has `maxBuffered` bytes waiting: the caller drops the message rather than queue it.
   */
  sendBinary(data: Uint8Array, maxBuffered = Infinity): boolean {
    const channel = this.channel;
    if (this.state !== 'open' || !channel || channel.readyState !== 'open') return false;
    if (channel.bufferedAmount >= maxBuffered) return false;
    try {
      for (const chunk of chunkDirectMessage(DIRECT_BINARY, data)) channel.send(chunk);
      return true;
    } catch {
      this.close('send failed', false);
      return false;
    }
  }

  /** Ends the connection. `tellAgent` sends `close` through the relay so the agent stops waiting. */
  close(reason = 'closed', tellAgent = true): void {
    if (this.state === 'closed') return;
    const wasOpen = this.state === 'open';
    const started = this.state !== 'idle';
    this.state = 'closed';
    this.clearTimer();
    if (tellAgent && started) this.handlers.signal({ id: this.id, kind: 'close' });
    const { channel, pc } = this;
    this.channel = null;
    this.pc = null;
    if (channel) {
      channel.onopen = channel.onclose = channel.onerror = channel.onmessage = null;
      try {
        channel.close();
      } catch {
        /* already closed */
      }
    }
    if (pc) {
      pc.onicecandidate = pc.onconnectionstatechange = null;
      try {
        pc.close();
      } catch {
        /* already closed */
      }
    }
    this.handlers.closed(reason, wasOpen);
  }

  private async addCandidate(candidate: string, mid?: string): Promise<void> {
    await this.pc?.addIceCandidate({ candidate, sdpMid: mid ?? '0' });
  }

  private onMessage(data: unknown): void {
    if (this.state !== 'open') return;
    if (!(data instanceof ArrayBuffer)) {
      this.close('protocol error');
      return;
    }
    let msg;
    try {
      msg = this.reassembler.push(new Uint8Array(data));
    } catch {
      this.close('protocol error');
      return;
    }
    if (!msg) return;
    if (msg.kind === DIRECT_BINARY) {
      const { buffer, byteOffset, byteLength } = msg.data;
      this.handlers.binary(byteOffset === 0 && byteLength === buffer.byteLength ? (buffer as ArrayBuffer) : (buffer.slice(byteOffset, byteOffset + byteLength) as ArrayBuffer));
      return;
    }
    let parsed: { event?: unknown; payload?: unknown };
    try {
      parsed = JSON.parse(this.decoder.decode(msg.data));
    } catch {
      return;
    }
    if (parsed && typeof parsed.event === 'string') this.handlers.json(parsed.event, parsed.payload);
  }

  private clearTimer(): void {
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
  }
}

function makeId(): string {
  const c = globalThis.crypto;
  if (c?.randomUUID) return c.randomUUID();
  return `d${Date.now().toString(36)}${Math.random().toString(36).slice(2, 10)}`;
}
