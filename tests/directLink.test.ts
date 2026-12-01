import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { DirectLink, directRetryDelayMs, type DirectSignalOut } from '../src/lib/directLink.js';
import { DIRECT_BINARY, DIRECT_JSON, DirectReassembler, chunkDirectMessage } from '../src/lib/directFraming.js';
import { sleep } from './helpers.js';

class FakeChannel {
  binaryType = '';
  readyState = 'connecting';
  onopen: (() => void) | null = null;
  onclose: (() => void) | null = null;
  onerror: (() => void) | null = null;
  onmessage: ((e: { data: unknown }) => void) | null = null;
  sent: Uint8Array[] = [];
  bufferedAmount = 0;
  send(d: Uint8Array) {
    this.sent.push(d);
  }
  close() {
    this.readyState = 'closed';
  }
  open() {
    this.readyState = 'open';
    this.onopen?.();
  }
}

class FakePeer {
  label = '';
  init: RTCDataChannelInit | undefined;
  channel = new FakeChannel();
  connectionState = 'new';
  onicecandidate: ((e: { candidate: { candidate: string; sdpMid: string | null } | null }) => void) | null = null;
  onconnectionstatechange: (() => void) | null = null;
  localDescription: { type: string; sdp: string } | null = null;
  remote: { type: string; sdp: string } | null = null;
  candidates: RTCIceCandidateInit[] = [];
  closed = false;
  constructor(readonly config: RTCConfiguration) {}
  createDataChannel(label: string, init?: RTCDataChannelInit) {
    this.label = label;
    this.init = init;
    return this.channel;
  }
  async createOffer() {
    return { type: 'offer', sdp: 'v=0 fake offer' };
  }
  async setLocalDescription(d: { type: string; sdp: string }) {
    this.localDescription = d;
  }
  async setRemoteDescription(d: { type: string; sdp: string }) {
    this.remote = d;
  }
  async addIceCandidate(c: RTCIceCandidateInit) {
    this.candidates.push(c);
  }
  close() {
    this.closed = true;
  }
}

function makeLink(timeoutMs = 15_000) {
  const peers: FakePeer[] = [];
  const signals: DirectSignalOut[] = [];
  const events: string[] = [];
  const binaries: ArrayBuffer[] = [];
  const jsons: [string, unknown][] = [];
  const link = new DirectLink(
    'pc-1',
    [{ urls: 'stun:stun.example.test' }],
    {
      signal: (s) => signals.push(s),
      open: () => events.push('open'),
      closed: (reason, wasOpen) => events.push(`closed:${reason}:${wasOpen}`),
      binary: (b) => binaries.push(b),
      json: (e, p) => jsons.push([e, p]),
    },
    (config) => {
      const p = new FakePeer(config);
      peers.push(p);
      return p as unknown as RTCPeerConnection;
    },
    timeoutMs,
  );
  return { link, peers, signals, events, binaries, jsons };
}

describe('DirectLink', () => {
  test('offers a reliable ordered deskbridge channel with the relay ICE servers', async () => {
    const { link, peers, signals } = makeLink();
    await link.start();
    const pc = peers[0];
    assert.deepEqual(pc.config.iceServers, [{ urls: 'stun:stun.example.test' }]);
    assert.equal(pc.label, 'deskbridge');
    assert.deepEqual(pc.init, { ordered: true });
    assert.equal(pc.channel.binaryType, 'arraybuffer');
    assert.deepEqual(signals, [{ id: link.id, kind: 'offer', sdp: 'v=0 fake offer' }]);
    assert.match(link.id, /^[A-Za-z0-9_-]{1,64}$/);
    link.close();
  });

  test('trickles candidates both ways, queuing remote ones until the answer', async () => {
    const { link, peers, signals } = makeLink();
    await link.start();
    const pc = peers[0];
    pc.onicecandidate!({ candidate: { candidate: 'candidate:1 1 udp 9 10.0.0.5 5000 typ host', sdpMid: '0' } });
    pc.onicecandidate!({ candidate: null });
    assert.deepEqual(signals.at(-1), { id: link.id, kind: 'candidate', candidate: 'candidate:1 1 udp 9 10.0.0.5 5000 typ host', mid: '0' });
    assert.equal(signals.length, 2);

    await link.handleSignal({ id: link.id, kind: 'candidate', candidate: 'candidate:early', mid: '0' });
    await link.handleSignal({ id: 'someone-else', kind: 'answer', sdp: 'wrong' });
    assert.equal(pc.remote, null);
    assert.equal(pc.candidates.length, 0);
    await link.handleSignal({ id: link.id, kind: 'answer', sdp: 'v=0 answer' });
    assert.deepEqual(pc.remote, { type: 'answer', sdp: 'v=0 answer' });
    await link.handleSignal({ id: link.id, kind: 'candidate', candidate: 'candidate:late' });
    assert.deepEqual(pc.candidates, [
      { candidate: 'candidate:early', sdpMid: '0' },
      { candidate: 'candidate:late', sdpMid: '0' },
    ]);
    link.close();
  });

  test('once open, receives chunked frames and JSON and sends JSON in chunks', async () => {
    const { link, peers, events, binaries, jsons } = makeLink();
    await link.start();
    const ch = peers[0].channel;
    assert.equal(link.sendJson('host:frame_ack', { seq: 1 }), false, 'nothing is sent before the channel opens');
    ch.open();
    assert.deepEqual(events, ['open']);
    assert.ok(link.isOpen);

    const frame = new Uint8Array(40_000).map((_, i) => i);
    for (const c of chunkDirectMessage(DIRECT_BINARY, frame)) ch.onmessage!({ data: c.slice().buffer });
    assert.equal(binaries.length, 1);
    assert.deepEqual(new Uint8Array(binaries[0]), frame);
    for (const c of chunkDirectMessage(DIRECT_JSON, new TextEncoder().encode(JSON.stringify({ event: 'host:cursor', payload: { x: 0.5 } })))) {
      ch.onmessage!({ data: c.slice().buffer });
    }
    assert.deepEqual(jsons, [['host:cursor', { x: 0.5 }]]);

    const input = { type: 'text', text: 'x'.repeat(20_000) };
    assert.equal(link.sendJson('client:input', input), true);
    assert.equal(ch.sent.length, 2);
    const r = new DirectReassembler();
    const msg = ch.sent.map((c) => r.push(c)).find((m) => m !== null)!;
    assert.equal(msg.kind, DIRECT_JSON);
    assert.deepEqual(JSON.parse(new TextDecoder().decode(msg.data)), { event: 'client:input', payload: input });
    link.close();
  });

  test('sends binary Talk packets as kind 1 and drops them while the channel is backed up', async () => {
    const { link, peers } = makeLink();
    await link.start();
    const ch = peers[0].channel;
    const packet = new Uint8Array([0x44, 0x03, 0, 2, 0x7b, 0x7d, 9]);
    assert.equal(link.sendBinary(packet), false, 'not before the channel opens');
    ch.open();
    assert.equal(link.sendBinary(packet, 1024), true);
    assert.deepEqual(Array.from(ch.sent[0]), [DIRECT_BINARY | 0x80, ...packet]);
    ch.bufferedAmount = 1024;
    assert.equal(link.sendBinary(packet, 1024), false, 'dropped, not queued');
    assert.equal(ch.sent.length, 1);
    link.close();
  });

  test('a protocol error drops the channel', async () => {
    const { link, peers, events, signals } = makeLink();
    await link.start();
    peers[0].channel.open();
    peers[0].channel.onmessage!({ data: new Uint8Array([0x85, 1]).buffer });
    assert.ok(link.isClosed);
    assert.deepEqual(events, ['open', 'closed:protocol error:true']);
    assert.equal(signals.at(-1)!.kind, 'close');
    assert.ok(peers[0].closed);
  });

  test('times out, tells the agent, and reports a failure that never opened', async () => {
    const { link, events, signals, peers } = makeLink(30);
    await link.start();
    await sleep(80);
    assert.deepEqual(events, ['closed:timed out:false']);
    assert.deepEqual(signals.at(-1), { id: link.id, kind: 'close' });
    assert.ok(peers[0].closed);
  });

  test('closes without echoing when the agent declines, the channel closes or ICE fails', async () => {
    for (const end of ['decline', 'channel', 'ice'] as const) {
      const { link, peers, events, signals } = makeLink();
      await link.start();
      const pc = peers[0];
      if (end === 'decline') await link.handleSignal({ id: link.id, kind: 'close' });
      if (end === 'channel') {
        pc.channel.open();
        pc.channel.onclose!();
      }
      if (end === 'ice') {
        pc.connectionState = 'failed';
        pc.onconnectionstatechange!();
      }
      assert.ok(link.isClosed, end);
      assert.equal(signals.filter((s) => s.kind === 'close').length, 0, end);
      assert.equal(events.filter((e) => e.startsWith('closed:')).length, 1, end);
      link.close();
      assert.equal(events.filter((e) => e.startsWith('closed:')).length, 1, 'closed is reported once');
    }
  });

  test('retry delay doubles from 30 s to at most 5 minutes', () => {
    assert.deepEqual([1, 2, 3, 4, 5, 6].map(directRetryDelayMs), [30_000, 60_000, 120_000, 240_000, 300_000, 300_000]);
  });
});
