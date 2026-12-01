/**
 * Direct connection (T15) data channel framing: every message is split into chunks of at most
 * DIRECT_CHUNK_BYTES so no SCTP message exceeds the size every WebRTC stack accepts. Byte 0 of each
 * chunk is the message kind, with DIRECT_LAST set on the final chunk. Spec: docs/specs/direct-connection.md.
 */

/** A binary DeskBridge message (v2 frame or audio packet), exactly as on the relay WebSocket. */
export const DIRECT_BINARY = 1;
/** A UTF-8 JSON `{ event, payload }`. */
export const DIRECT_JSON = 2;
export const DIRECT_LAST = 0x80;
/** Largest data channel message we send, header byte included (16 KiB). */
export const DIRECT_CHUNK_BYTES = 16 * 1024;
/** Largest reassembled message we accept, like the relay's WebSocket limit. */
export const DIRECT_MAX_MESSAGE_BYTES = 8 * 1024 * 1024;

export type DirectKind = typeof DIRECT_BINARY | typeof DIRECT_JSON;

/** Splits one message into data channel chunks. An empty message is one chunk holding only the header. */
export function chunkDirectMessage(kind: DirectKind, data: Uint8Array, chunkBytes = DIRECT_CHUNK_BYTES): Uint8Array<ArrayBuffer>[] {
  const room = chunkBytes - 1;
  const chunks: Uint8Array<ArrayBuffer>[] = [];
  let offset = 0;
  do {
    const end = Math.min(data.length, offset + room);
    const chunk = new Uint8Array(1 + end - offset);
    chunk[0] = kind | (end === data.length ? DIRECT_LAST : 0);
    chunk.set(data.subarray(offset, end), 1);
    chunks.push(chunk);
    offset = end;
  } while (offset < data.length);
  return chunks;
}

export type DirectMessage = { kind: DirectKind; data: Uint8Array };

/** Joins chunks back into messages. Throws on a protocol error; the caller then drops the channel. */
export class DirectReassembler {
  private parts: Uint8Array[] = [];
  private size = 0;
  private kind: DirectKind | 0 = 0;

  /** Returns the completed message when `chunk` was its last chunk, otherwise null. */
  push(chunk: Uint8Array): DirectMessage | null {
    if (chunk.length === 0) throw new Error('empty chunk');
    const kind = chunk[0] & ~DIRECT_LAST;
    if (kind !== DIRECT_BINARY && kind !== DIRECT_JSON) throw new Error(`unknown kind ${kind}`);
    if (this.kind !== 0 && kind !== this.kind) throw new Error('kind changed mid-message');
    this.kind = kind;
    this.size += chunk.length - 1;
    if (this.size > DIRECT_MAX_MESSAGE_BYTES) throw new Error('message too big');
    this.parts.push(chunk.subarray(1));
    if ((chunk[0] & DIRECT_LAST) === 0) return null;
    const data = this.parts.length === 1 ? this.parts[0].slice() : concat(this.parts, this.size);
    const done: DirectMessage = { kind, data };
    this.parts = [];
    this.size = 0;
    this.kind = 0;
    return done;
  }
}

function concat(parts: Uint8Array[], size: number): Uint8Array {
  const out = new Uint8Array(size);
  let at = 0;
  for (const p of parts) {
    out.set(p, at);
    at += p.length;
  }
  return out;
}
