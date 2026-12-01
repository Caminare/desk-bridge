import { describe, test } from 'node:test';
import assert from 'node:assert/strict';
import { TalkPacketizer, checkTalkSupport } from '../src/lib/talkCapture.js';
import { parseAudioPacket } from '../src/lib/audioProtocol.js';
import { TALK_DEFAULTS } from '../src/lib/talkConfig.js';

describe('Talk packetizer', () => {
  test('wraps Opus in mono 48 kHz audio packets with the host id and a running seq', () => {
    const p = new TalkPacketizer();
    const opus = new Uint8Array([0x78, 0x01, 0x02]);
    const a = parseAudioPacket(p.next('pc-1', opus))!;
    const b = parseAudioPacket(p.next('pc-1', opus))!;
    assert.deepEqual(a.header, { hostId: 'pc-1', seq: 0, sr: 48000, ch: 1, dur: TALK_DEFAULTS.frameMs });
    assert.equal(b.header.seq, 1);
  });

  test('the seq wraps at 2^32', () => {
    const p = new TalkPacketizer();
    (p as unknown as { seq: number }).seq = 0xffffffff;
    assert.equal(parseAudioPacket(p.next('pc-1', new Uint8Array([1])))!.header.seq, 0xffffffff);
    assert.equal(parseAudioPacket(p.next('pc-1', new Uint8Array([1])))!.header.seq, 0);
  });

  test('counts sent and dropped packets', () => {
    const p = new TalkPacketizer();
    p.count(true);
    p.count(true);
    p.count(false);
    assert.deepEqual(p.stats(), { sent: 2, dropped: 1 });
  });

  test('an empty Opus packet is refused', () => {
    assert.throws(() => new TalkPacketizer().next('pc-1', new Uint8Array(0)));
  });
});

describe('Talk support', () => {
  test('reports a reason when the browser has no microphone API (as in Node)', async () => {
    const support = await checkTalkSupport();
    assert.equal(support.ok, false);
    assert.ok(!support.ok && support.reason.length > 0);
  });
});
