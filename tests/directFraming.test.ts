import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import {
  DIRECT_BINARY,
  DIRECT_CHUNK_BYTES,
  DIRECT_JSON,
  DIRECT_MAX_MESSAGE_BYTES,
  DirectReassembler,
  chunkDirectMessage,
} from '../src/lib/directFraming.js';

describe('direct connection framing', () => {
  test('matches the agent: "hello" in 4-byte chunks', () => {
    // Same vector as DirectFramingTests.cs in the agent.
    const chunks = chunkDirectMessage(DIRECT_JSON, new TextEncoder().encode('hello'), 4).map((c) => [...c]);
    assert.deepEqual(chunks, [
      [0x02, 0x68, 0x65, 0x6c],
      [0x82, 0x6c, 0x6f],
    ]);
  });

  test('an empty message is one header-only chunk', () => {
    assert.deepEqual(chunkDirectMessage(DIRECT_BINARY, new Uint8Array()).map((c) => [...c]), [[0x81]]);
  });

  test('no chunk exceeds 16 KiB and a large message round-trips', () => {
    const data = new Uint8Array(100_000).map((_, i) => i * 7);
    const chunks = chunkDirectMessage(DIRECT_BINARY, data);
    assert.ok(chunks.every((c) => c.length <= DIRECT_CHUNK_BYTES));
    assert.equal(chunks.length, Math.ceil(data.length / (DIRECT_CHUNK_BYTES - 1)));
    const r = new DirectReassembler();
    let out = null;
    for (const [i, c] of chunks.entries()) {
      out = r.push(c);
      assert.equal(out === null, i < chunks.length - 1);
    }
    assert.equal(out!.kind, DIRECT_BINARY);
    assert.deepEqual(out!.data, data);
  });

  test('messages follow each other on one reassembler', () => {
    const r = new DirectReassembler();
    const a = chunkDirectMessage(DIRECT_JSON, new Uint8Array([1, 2, 3]), 2);
    const b = chunkDirectMessage(DIRECT_BINARY, new Uint8Array([9]));
    const got = [...a, ...b].map((c) => r.push(c)).filter((m) => m !== null);
    assert.deepEqual(got.map((m) => [m!.kind, [...m!.data]]), [
      [DIRECT_JSON, [1, 2, 3]],
      [DIRECT_BINARY, [9]],
    ]);
  });

  test('protocol errors throw', () => {
    assert.throws(() => new DirectReassembler().push(new Uint8Array()));
    assert.throws(() => new DirectReassembler().push(new Uint8Array([0x83, 1])), /unknown kind/);
    const r = new DirectReassembler();
    r.push(new Uint8Array([DIRECT_JSON, 1]));
    assert.throws(() => r.push(new Uint8Array([0x81, 2])), /kind changed/);
    const big = new DirectReassembler();
    const chunk = new Uint8Array(1024 * 1024 + 1);
    chunk[0] = DIRECT_BINARY;
    assert.throws(() => {
      for (let i = 0; i <= DIRECT_MAX_MESSAGE_BYTES / (chunk.length - 1); i++) big.push(chunk);
    }, /too big/);
  });
});
