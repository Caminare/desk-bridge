/**
 * DeskBridge binary audio packet (Listen, see docs/specs/listen-audio.md). Same envelope as frames:
 *
 *   byte 0     0x44 ('D')
 *   byte 1     0x03 (audio packet)
 *   bytes 2-3  big-endian uint16 header length N
 *   bytes 4..  N bytes of UTF-8 JSON header: { hostId?, seq, sr: 48000, ch: 1 | 2, dur }
 *   rest       one Opus packet (non-empty)
 *
 * `seq` is a uint32 packet counter that wraps; `dur` is the packet duration in ms. The relay rewrites
 * `hostId` to the host that registered the sending socket, exactly like frames.
 */
import { FRAME_MAGIC } from './frameProtocol.js';

export const AUDIO_PACKET = 0x03;
export const AUDIO_SAMPLE_RATE = 48000;
const UINT32_MAX = 0xffffffff;

export interface AudioPacketHeader {
  hostId?: string;
  seq: number;
  sr: number;
  ch: number;
  dur: number;
}

export interface ParsedAudioPacket {
  header: AudioPacketHeader;
  /** Offset of the Opus packet within the message; it runs to the end. */
  payloadOffset: number;
}

const textDecoder = new TextDecoder();
const textEncoder = new TextEncoder();

/** True when the message carries the audio version byte (checked before handing it to `parseFrame`). */
export function isAudioPacket(buf: Uint8Array): boolean {
  return buf.length >= 2 && buf[0] === FRAME_MAGIC && buf[1] === AUDIO_PACKET;
}

function validHeader(h: unknown): h is AudioPacketHeader {
  if (!h || typeof h !== 'object' || Array.isArray(h)) return false;
  const { seq, sr, ch, dur } = h as Record<string, unknown>;
  if (typeof seq !== 'number' || !Number.isInteger(seq) || seq < 0 || seq > UINT32_MAX) return false;
  if (sr !== AUDIO_SAMPLE_RATE) return false;
  if (ch !== 1 && ch !== 2) return false;
  if (typeof dur !== 'number' || !Number.isFinite(dur) || dur <= 0) return false;
  return true;
}

/** Parses an audio packet. Returns null for anything malformed (wrong magic or version, bad lengths, bad JSON, bad fields, no payload). */
export function parseAudioPacket(buf: Uint8Array): ParsedAudioPacket | null {
  if (buf.length < 5 || !isAudioPacket(buf)) return null;
  const headerLen = (buf[2] << 8) | buf[3];
  const payloadOffset = 4 + headerLen;
  if (buf.length <= payloadOffset) return null;
  let header: unknown;
  try {
    header = JSON.parse(textDecoder.decode(buf.subarray(4, payloadOffset)));
  } catch {
    return null;
  }
  if (!validHeader(header)) return null;
  return { header, payloadOffset };
}

function build(header: AudioPacketHeader, payload: Uint8Array): Uint8Array | null {
  const headerBytes = textEncoder.encode(JSON.stringify(header));
  if (headerBytes.length > 0xffff) return null;
  const out = new Uint8Array(4 + headerBytes.length + payload.length);
  out[0] = FRAME_MAGIC;
  out[1] = AUDIO_PACKET;
  out[2] = (headerBytes.length >> 8) & 0xff;
  out[3] = headerBytes.length & 0xff;
  out.set(headerBytes, 4);
  out.set(payload, 4 + headerBytes.length);
  return out;
}

/** Builds an audio packet. The header is serialised in the key order given. Throws on an invalid header or an empty payload. */
export function encodeAudioPacket(header: AudioPacketHeader, payload: Uint8Array): Uint8Array {
  if (!validHeader(header)) throw new Error('invalid audio packet header');
  if (payload.length === 0) throw new Error('empty audio payload');
  const out = build(header, payload);
  if (!out) throw new Error('audio packet header too large');
  return out;
}

/** Returns a copy of the packet with a replaced header (Opus bytes untouched). */
export function rewriteAudioHeader(buf: Uint8Array, parsed: ParsedAudioPacket, header: AudioPacketHeader): Uint8Array | null {
  return build(header, buf.subarray(parsed.payloadOffset));
}
