import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { parseIceServers, sanitizeRtcSignal } from '../server/directSignal.js';

describe('direct connection signalling checks', () => {
  test('keeps well-formed signals for the allowed kinds only', () => {
    const offer = ['offer', 'candidate', 'close'] as const;
    assert.deepEqual(sanitizeRtcSignal({ id: 'a-1', kind: 'offer', sdp: 'v=0', extra: 1 }, offer), { id: 'a-1', kind: 'offer', sdp: 'v=0' });
    assert.deepEqual(sanitizeRtcSignal({ id: 'a', kind: 'candidate', candidate: '', mid: null }, offer), { id: 'a', kind: 'candidate', candidate: '' });
    assert.deepEqual(sanitizeRtcSignal({ id: 'a', kind: 'close', sdp: 'ignored' }, offer), { id: 'a', kind: 'close' });
    assert.equal(sanitizeRtcSignal({ id: 'a', kind: 'answer', sdp: 'v=0' }, offer), undefined);
    assert.equal(sanitizeRtcSignal({ id: '', kind: 'offer', sdp: 'v=0' }, offer), undefined);
    assert.equal(sanitizeRtcSignal({ id: 'x'.repeat(65), kind: 'offer', sdp: 'v=0' }, offer), undefined);
    assert.equal(sanitizeRtcSignal({ id: 'a', kind: 'offer', sdp: '' }, offer), undefined);
    assert.equal(sanitizeRtcSignal({ id: 'a', kind: 'candidate', candidate: 'c'.repeat(1025) }, offer), undefined);
    assert.equal(sanitizeRtcSignal({ id: 'a', kind: 'candidate', candidate: 'c', mid: 3 }, offer), undefined);
  });

  test('parses DESKBRIDGE_ICE_SERVERS and drops bad entries with a warning', () => {
    assert.deepEqual(parseIceServers(undefined), { servers: [] });
    assert.deepEqual(parseIceServers('  '), { servers: [] });
    assert.match(parseIceServers('{nope').warning!, /not valid JSON/);
    assert.match(parseIceServers('{"urls":"stun:x"}').warning!, /JSON array/);
    const r = parseIceServers(
      JSON.stringify([
        { urls: 'stun:stun.example.test:3478' },
        { urls: 'turn:turn.example.test', username: 'u', credential: 'p' },
        { urls: 'http://evil' },
        { urls: 'stun:x', username: 5 },
      ]),
    );
    assert.deepEqual(r.servers, [
      { urls: 'stun:stun.example.test:3478' },
      { urls: 'turn:turn.example.test', username: 'u', credential: 'p' },
    ]);
    assert.match(r.warning!, /ignored 2/);
    assert.doesNotMatch(r.warning!, /p"/);
    const many = parseIceServers(JSON.stringify(Array.from({ length: 10 }, (_, i) => ({ urls: `stun:s${i}` }))));
    assert.equal(many.servers.length, 8);
  });
});
