import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import {
  encodeAudioPacket,
  isAudioPacket,
  parseAudioPacket,
  rewriteAudioHeader,
  type AudioPacketHeader,
} from '../src/lib/audioProtocol.js';
import { encodeFrame, parseFrame } from '../src/lib/frameProtocol.js';

const opus = new Uint8Array([0xfc, 0xff, 0xfe]);
const header: AudioPacketHeader = { seq: 7, sr: 48000, ch: 2, dur: 20 };

test('audio packet round trip', () => {
  const buf = encodeAudioPacket({ hostId: 'pc-1', ...header }, opus);
  assert.equal(buf[0], 0x44);
  assert.equal(buf[1], 0x03);
  const p = parseAudioPacket(buf)!;
  assert.deepEqual(p.header, { hostId: 'pc-1', seq: 7, sr: 48000, ch: 2, dur: 20 });
  assert.deepEqual(Array.from(buf.subarray(p.payloadOffset)), [0xfc, 0xff, 0xfe]);
});

test('mono, seq 0 and uint32 max are valid', () => {
  for (const h of [{ ...header, ch: 1 }, { ...header, seq: 0 }, { ...header, seq: 0xffffffff }, { ...header, dur: 2.5 }]) {
    assert.ok(parseAudioPacket(encodeAudioPacket(h, opus)), JSON.stringify(h));
  }
});

test('encodeAudioPacket refuses invalid headers and empty payloads', () => {
  assert.throws(() => encodeAudioPacket(header, new Uint8Array(0)));
  assert.throws(() => encodeAudioPacket({ ...header, seq: -1 }, opus));
  assert.throws(() => encodeAudioPacket({ ...header, sr: 44100 }, opus));
  assert.throws(() => encodeAudioPacket({ ...header, ch: 6 }, opus));
  assert.throws(() => encodeAudioPacket({ ...header, dur: 0 }, opus));
});

test('audio packets and frames do not parse as each other', () => {
  const audio = encodeAudioPacket(header, opus);
  assert.equal(isAudioPacket(audio), true);
  assert.equal(parseFrame(audio), null, 'frame parser rejects version 3');
  const frame = encodeFrame(1, { seq: 7 }, opus);
  assert.equal(isAudioPacket(frame), false);
  assert.equal(parseAudioPacket(frame), null);
  assert.equal(isAudioPacket(new Uint8Array([0x44])), false);
});

test('rewriteAudioHeader keeps the Opus bytes', () => {
  const buf = encodeAudioPacket({ hostId: 'evil', ...header }, opus);
  const p = parseAudioPacket(buf)!;
  const out = rewriteAudioHeader(buf, p, { ...p.header, hostId: 'real' })!;
  const q = parseAudioPacket(out)!;
  assert.equal(q.header.hostId, 'real');
  assert.equal(q.header.seq, 7);
  assert.deepEqual(Array.from(out.subarray(q.payloadOffset)), [0xfc, 0xff, 0xfe]);
});

// Golden vectors shared with the C# agent: the `audio` list in tests/fixtures/frames/cases.json.
interface AudioAccept { name: string; expect: 'accept'; header: AudioPacketHeader; payload: string; file: string }
interface AudioReject { name: string; expect: 'reject'; reason: string; bytes: string }

const fixtureDir = new URL('./fixtures/frames/', import.meta.url);
const golden: Array<AudioAccept | AudioReject> = JSON.parse(readFileSync(new URL('cases.json', fixtureDir), 'utf8')).audio;
const fromHex = (h: string) => new Uint8Array(Buffer.from(h, 'hex'));

test('golden audio vectors include the shared packet and malformed cases', () => {
  const shared = golden.find((c) => c.name === 'a3_audio_packet') as AudioAccept;
  assert.ok(shared);
  const bytes = new Uint8Array(readFileSync(new URL(shared.file, fixtureDir)));
  const headerJson = '{"seq":7,"sr":48000,"ch":2,"dur":20}';
  const expected = Buffer.concat([Buffer.from([0x44, 0x03, 0x00, headerJson.length]), Buffer.from(headerJson), Buffer.from([0xfc, 0xff, 0xfe])]);
  assert.deepEqual(bytes, new Uint8Array(expected));
  assert.ok(golden.some((c) => c.expect === 'reject'));
});

for (const c of golden) {
  test(`golden audio vector: ${c.name}`, () => {
    if (c.expect === 'reject') {
      assert.equal(parseAudioPacket(fromHex(c.bytes)), null, c.reason);
      return;
    }
    const expected = new Uint8Array(readFileSync(new URL(c.file, fixtureDir)));
    assert.deepEqual(encodeAudioPacket(c.header, fromHex(c.payload)), expected, 're-encoded bytes match the .bin');
    const parsed = parseAudioPacket(expected);
    assert.ok(parsed);
    assert.deepEqual(parsed.header, c.header);
    assert.deepEqual(expected.subarray(parsed.payloadOffset), fromHex(c.payload));
    assert.equal(parseFrame(expected), null);
  });
}
