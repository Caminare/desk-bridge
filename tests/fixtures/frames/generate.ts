/**
 * Regenerates the golden frame vectors shared by the TypeScript and C# codec tests.
 *
 *   npx tsx tests/fixtures/frames/generate.ts
 *
 * `encodeFrame` in src/lib/frameProtocol.ts is the reference: the .bin files are its exact output,
 * and cases.json lets any other implementation re-encode and compare byte for byte.
 * Header objects are written in FrameHeader declaration order (the C# encoder emits that order).
 *
 * Listen audio packets (version byte 0x03, src/lib/audioProtocol.ts) share the envelope but not the
 * frame parser, so their vectors live in a separate `audio` list in cases.json (files `a3_*.bin`):
 * accept cases carry `header` (in AudioPacketHeader order: hostId, seq, sr, ch, dur) and the Opus
 * `payload` as hex; reject cases carry `bytes`. `cases` stays frames only.
 */
import { mkdirSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { encodeFrame, type FrameHeader } from '../../../src/lib/frameProtocol.js';
import { encodeAudioPacket, type AudioPacketHeader } from '../../../src/lib/audioProtocol.js';

const dir = dirname(fileURLToPath(import.meta.url));
mkdirSync(dir, { recursive: true });
for (const f of readdirSync(dir)) if (f.endsWith('.bin')) rmSync(join(dir, f));

const hex = (b: Uint8Array) => Buffer.from(b).toString('hex');
/** Deterministic fake "JPEG": SOI marker, a counter pattern, EOI marker. */
const jpeg = (len: number, seed: number) => {
  const b = new Uint8Array(len);
  for (let i = 0; i < len; i++) b[i] = (seed + i * 7) & 0xff;
  b[0] = 0xff;
  b[1] = 0xd8;
  b[len - 2] = 0xff;
  b[len - 1] = 0xd9;
  return b;
};

interface Tile { x: number; y: number; w: number; h: number; data: Uint8Array }
interface AcceptCase {
  name: string;
  expect: 'accept';
  version: 1 | 2 | 4;
  header: FrameHeader;
  tiles?: Array<{ x: number; y: number; w: number; h: number; data: string }>;
  payload?: string;
  file: string;
}
interface RejectCase { name: string; expect: 'reject'; reason: string; bytes: string }

const cases: Array<AcceptCase | RejectCase> = [];

function v1(name: string, header: FrameHeader, payload: Uint8Array) {
  const buf = encodeFrame(1, header, payload);
  writeFileSync(join(dir, `${name}.bin`), buf);
  cases.push({ name, expect: 'accept', version: 1, header, payload: hex(payload), file: `${name}.bin` });
}

function v2(name: string, header: FrameHeader, tiles: Tile[]) {
  const buf = encodeFrame(2, header, tiles);
  writeFileSync(join(dir, `${name}.bin`), buf);
  cases.push({
    name,
    expect: 'accept',
    version: 2,
    header,
    tiles: tiles.map((t) => ({ x: t.x, y: t.y, w: t.w, h: t.h, data: hex(t.data) })),
    file: `${name}.bin`,
  });
}

/** H.264 video frame (T13): the payload is one Annex B access unit, kept as `payload` like v1. */
function v4(name: string, header: FrameHeader, accessUnit: Uint8Array) {
  const buf = encodeFrame(4, header, accessUnit);
  writeFileSync(join(dir, `${name}.bin`), buf);
  cases.push({ name, expect: 'accept', version: 4, header, payload: hex(accessUnit), file: `${name}.bin` });
}

/** Fake Annex B access unit: SPS, PPS and IDR slice when `idr`, otherwise one non-IDR slice. */
const accessUnit = (idr: boolean, seed: number) => {
  const nal = (type: number, len: number) => {
    const b = new Uint8Array(4 + len);
    b.set([0, 0, 0, 1, type]);
    for (let i = 5; i < b.length; i++) b[i] = ((seed + i * 13) & 0xfe) | 1;
    return b;
  };
  const parts = idr ? [nal(0x67, 8), nal(0x68, 4), nal(0x65, 40)] : [nal(0x41, 24)];
  const out = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let off = 0;
  for (const p of parts) {
    out.set(p, off);
    off += p.length;
  }
  return out;
};

/** Hand-assembles a frame without validation so malformed inputs can be produced. */
function raw(version: number, header: string | object, payload: Uint8Array = new Uint8Array(0), headerLen?: number) {
  const hb = new TextEncoder().encode(typeof header === 'string' ? header : JSON.stringify(header));
  const n = headerLen ?? hb.length;
  const out = new Uint8Array(4 + hb.length + payload.length);
  out.set([0x44, version, (n >> 8) & 0xff, n & 0xff]);
  out.set(hb, 4);
  out.set(payload, 4 + hb.length);
  return out;
}

function reject(name: string, reason: string, bytes: Uint8Array) {
  cases.push({ name, expect: 'reject', reason, bytes: hex(bytes) });
}

// ---- Valid frames ---------------------------------------------------------------------------

v1('v1_full_frame', { hostId: 'host-1', seq: 1, activeWindow: 'Notepad', timestamp: 1700000000000 }, jpeg(40, 1));
v1('v1_empty_header', {}, jpeg(12, 2));

v2('v2_keyframe_single_tile', { hostId: 'host-1', seq: 2, activeWindow: 'Desktop', timestamp: 1700000000033, w: 128, h: 96, key: true }, [
  { x: 0, y: 0, w: 128, h: 96, data: jpeg(64, 3) },
]);

v2('v2_delta_multi_tile', { hostId: 'host-1', seq: 3, timestamp: 1700000000066, w: 1600, h: 900, key: false }, [
  { x: 0, y: 0, w: 64, h: 64, data: jpeg(20, 4) },
  { x: 64, y: 0, w: 128, h: 64, data: jpeg(33, 5) },
  { x: 1536, y: 836, w: 64, h: 64, data: jpeg(18, 6) },
]);

v2('v2_delta_no_tiles', { hostId: 'host-1', seq: 4, w: 640, h: 360, key: false }, []);

v2('v2_full_stats', {
  hostId: 'host-1',
  seq: 5,
  activeWindow: 'Visual Studio Code',
  timestamp: 1700000000099,
  w: 1600,
  h: 900,
  key: false,
  stats: {
    cap: 12.5,
    enc: 3.25,
    rtt: 48,
    kbps: 8123.75,
    q: 80,
    mw: 1600,
    ch: 7,
    tt: 225,
    inf: 3,
    brtt: 31.5,
    win: 256,
    cm: 'fast',
    sfps: 29.5,
    sm: 'ht',
    caps: 14.125,
    capc: 6.5,
    dif: 0.333,
    tick: 22.75,
    cfps: 30,
    pfps: 28,
    same: 2,
    drop: 1,
    rd: 0,
    kf: 1,
    kr: 'req',
    age: 0.5,
    snd: 17.1,
    lps: 240,
    kreq: 0,
  },
}, [{ x: 0, y: 0, w: 64, h: 64, data: jpeg(24, 7) }]);

v2('v2_unicode_and_escapes', {
  hostId: 'host-ç',
  seq: 6,
  activeWindow: 'Relatório – Configurações ☺ 😀 ‮ "aspas" \\ barra\n<tab>\t& \u0001\u001f\u007f    \'x\'',
  timestamp: 1700000000132,
  w: 64,
  h: 64,
  key: true,
}, [{ x: 0, y: 0, w: 64, h: 64, data: jpeg(16, 8) }]);

v2('v2_number_formatting', {
  seq: 123456789,
  timestamp: 1.7e12,
  w: 64,
  h: 64,
  key: false,
  stats: {
    cap: 1e-7,
    enc: 0.000001,
    rtt: 1e21,
    kbps: 123456789012345680000,
    q: -0.5,
    mw: 1.5e300,
    ch: 5e-324,
    tt: 0.1,
    inf: 100,
    brtt: 1234.5678,
    win: 0.30000000000000004,
    sfps: 1e15,
    caps: 999999999999999.9,
    capc: 4.35,
  },
}, [{ x: 0, y: 0, w: 64, h: 64, data: jpeg(8, 9) }]);

v2('v2_region_keyframe', { hostId: 'host-1', seq: 7, timestamp: 1700000000165, w: 1280, h: 720, key: true, region: [640, 360, 1280, 720, 2560, 1440] }, [
  { x: 0, y: 0, w: 1280, h: 720, data: jpeg(30, 11) },
]);

v2('v2_region_delta', { seq: 8, w: 960, h: 540, key: false, region: [0, 0, 1920, 1080, 3840, 2160] }, [
  { x: 64, y: 64, w: 64, h: 64, data: jpeg(14, 12) },
]);

v4('v4_idr', { hostId: 'host-1', seq: 9, timestamp: 1700000000198, w: 1600, h: 900, key: true, codec: 'avc1.42C028' }, accessUnit(true, 13));

v4('v4_delta_stats', {
  seq: 10,
  timestamp: 1700000000231,
  w: 1600,
  h: 900,
  key: false,
  codec: 'avc1.42C028',
  stats: { enc: 4.5, q: 62, mw: 1600, ve: 'hw', vb: 3456 },
}, accessUnit(false, 14));

v4('v4_region_idr', { seq: 11, w: 1280, h: 720, key: true, region: [640, 360, 1280, 720, 2560, 1440], codec: 'avc1.42e01f' }, accessUnit(true, 15));

// ---- Malformed frames -----------------------------------------------------------------------

const t64 = jpeg(10, 10);
const okHeader = (r: unknown, extra: object = {}) => ({ w: 128, h: 128, key: false, r, ...extra });

reject('bad_magic', 'byte 0 is not 0x44', Uint8Array.from([0x45, 1, 0, 0, 1]));
reject('bad_version', 'version byte is not 1, 2 or 4', Uint8Array.from([0x44, 9, 0, 0, 1]));
reject('v4_no_codec', 'video frame without a codec', raw(4, { w: 64, h: 64, key: true }, accessUnit(true, 1)));
reject('v4_bad_codec', 'codec is not avc1. and six hex digits', raw(4, { w: 64, h: 64, key: true, codec: 'avc1.42E01' }, accessUnit(true, 1)));
reject('v4_odd_width', 'video frame width must be even', raw(4, { w: 63, h: 64, key: true, codec: 'avc1.42E01F' }, accessUnit(true, 1)));
reject('v4_empty_payload', 'video frame without an access unit', raw(4, { w: 64, h: 64, key: true, codec: 'avc1.42E01F' }));
reject('v4_bad_region', 'video frame region outside the monitor', raw(4, { w: 64, h: 64, key: true, codec: 'avc1.42E01F', region: [0, 0, 100, 100, 50, 50] }, accessUnit(true, 1)));
reject('too_short', 'fewer than 5 bytes', Uint8Array.from([0x44, 1, 0, 0]));
reject('header_past_buffer', 'declared header length exceeds the buffer', Uint8Array.from([0x44, 1, 0, 50, 1]));
reject('header_bad_json', 'header is not valid JSON', raw(2, '{nope', t64));
reject('header_empty', 'zero-length header', raw(1, '', t64));
reject('header_null', 'header JSON is null', raw(1, 'null', t64));
reject('v1_empty_payload', 'v1 frame without a JPEG', raw(1, { hostId: 'a' }));
reject('v2_w_zero', 'w must be >= 1', raw(2, okHeader([0, 0, 64, 64, 10], { w: 0 }), t64));
reject('v2_w_fractional', 'w must be an integer', raw(2, okHeader([0, 0, 64, 64, 10], { w: 64.5 }), t64));
reject('v2_h_too_large', 'h must be <= 16384', raw(2, okHeader([0, 0, 64, 64, 10], { h: 16385 }), t64));
reject('v2_h_missing', 'h is absent', raw(2, { w: 128, key: false, r: [0, 0, 64, 64, 10] }, t64));
reject('v2_r_missing', 'r is absent', raw(2, { w: 128, h: 128, key: false }, t64));
reject('v2_r_not_array', 'r is not an array', raw(2, okHeader('nope'), t64));
reject('v2_r_not_multiple_of_5', 'r length is not a multiple of 5', raw(2, okHeader([0, 0, 64, 64]), t64));
reject('v2_tile_fractional', 'tile x is not an integer', raw(2, okHeader([0.5, 0, 64, 64, 10]), t64));
reject('v2_tile_negative_x', 'tile x < 0', raw(2, okHeader([-1, 0, 64, 64, 10]), t64));
reject('v2_tile_zero_width', 'tile w <= 0', raw(2, okHeader([0, 0, 0, 64, 10]), t64));
reject('v2_tile_out_of_bounds', 'tile x + w > frame w', raw(2, okHeader([100, 0, 64, 64, 10]), t64));
reject('v2_tile_zero_length', 'tile len <= 0', raw(2, okHeader([0, 0, 64, 64, 0]), t64));
reject('v2_tile_length_overflow', 'tile len runs past the buffer', raw(2, okHeader([0, 0, 64, 64, 11]), t64));
reject('v2_truncated_payload', 'payload shorter than the sum of tile lengths', raw(2, okHeader([0, 0, 64, 64, 10, 64, 0, 64, 64, 10]), t64));
reject('v2_trailing_bytes', 'payload longer than the sum of tile lengths', raw(2, okHeader([0, 0, 64, 64, 10]), jpeg(11, 11)));
reject('v2_region_not_array', 'region is not an array', raw(2, okHeader([0, 0, 64, 64, 10], { region: 'top' }), t64));
reject('v2_region_short', 'region has fewer than 6 numbers', raw(2, okHeader([0, 0, 64, 64, 10], { region: [0, 0, 10, 10, 100] }), t64));
reject('v2_region_fractional', 'region x is not an integer', raw(2, okHeader([0, 0, 64, 64, 10], { region: [0.5, 0, 10, 10, 100, 100] }), t64));
reject('v2_region_string_number', 'region holds a string', raw(2, okHeader([0, 0, 64, 64, 10], { region: ['0', 0, 10, 10, 100, 100] }), t64));
reject('v2_region_negative', 'region y < 0', raw(2, okHeader([0, 0, 64, 64, 10], { region: [0, -1, 10, 10, 100, 100] }), t64));
reject('v2_region_empty', 'region w < 1', raw(2, okHeader([0, 0, 64, 64, 10], { region: [0, 0, 0, 10, 100, 100] }), t64));
reject('v2_region_outside', 'region x + w > sw', raw(2, okHeader([0, 0, 64, 64, 10], { region: [95, 0, 10, 10, 100, 100] }), t64));
reject('v2_region_monitor_too_large', 'region sh > 16384', raw(2, okHeader([0, 0, 64, 64, 10], { region: [0, 0, 10, 10, 100, 16385] }), t64));
reject('v2_keyframe_without_tiles', 'key=true with zero tiles', raw(2, okHeader([], { key: true })));

// ---- Audio packets (Listen) ------------------------------------------------------------------

interface AudioAcceptCase { name: string; expect: 'accept'; header: AudioPacketHeader; payload: string; file: string }
const audio: Array<AudioAcceptCase | RejectCase> = [];

function a3(name: string, header: AudioPacketHeader, payload: Uint8Array) {
  const buf = encodeAudioPacket(header, payload);
  writeFileSync(join(dir, `${name}.bin`), buf);
  audio.push({ name, expect: 'accept', header, payload: hex(payload), file: `${name}.bin` });
}

function audioReject(name: string, reason: string, bytes: Uint8Array) {
  audio.push({ name, expect: 'reject', reason, bytes: hex(bytes) });
}

const opus = Uint8Array.from([0xfc, 0xff, 0xfe]);
a3('a3_audio_packet', { seq: 7, sr: 48000, ch: 2, dur: 20 }, opus);

const okAudio = (extra: object = {}) => ({ seq: 1, sr: 48000, ch: 2, dur: 20, ...extra });
audioReject('a3_bad_magic', 'byte 0 is not 0x44', Uint8Array.from([0x45, 3, 0, 2, 0x7b, 0x7d, 0xfc]));
audioReject('a3_frame_version', 'version byte is not 3', raw(1, okAudio(), opus));
audioReject('a3_too_short', 'fewer than 5 bytes', Uint8Array.from([0x44, 3, 0, 0]));
audioReject('a3_header_past_buffer', 'declared header length exceeds the buffer', raw(3, okAudio(), new Uint8Array(0), 200));
audioReject('a3_header_bad_json', 'header is not valid JSON', raw(3, '{nope', opus));
audioReject('a3_header_null', 'header JSON is null', raw(3, 'null', opus));
audioReject('a3_empty_payload', 'no Opus packet after the header', raw(3, okAudio()));
audioReject('a3_seq_missing', 'seq is absent', raw(3, { sr: 48000, ch: 2, dur: 20 }, opus));
audioReject('a3_seq_negative', 'seq < 0', raw(3, okAudio({ seq: -1 }), opus));
audioReject('a3_seq_fractional', 'seq is not an integer', raw(3, okAudio({ seq: 1.5 }), opus));
audioReject('a3_seq_too_large', 'seq > uint32 max', raw(3, okAudio({ seq: 4294967296 }), opus));
audioReject('a3_seq_string', 'seq is a string', raw(3, okAudio({ seq: '1' }), opus));
audioReject('a3_sr_44100', 'sr is not 48000', raw(3, okAudio({ sr: 44100 }), opus));
audioReject('a3_ch_zero', 'ch is not 1 or 2', raw(3, okAudio({ ch: 0 }), opus));
audioReject('a3_ch_three', 'ch is not 1 or 2', raw(3, okAudio({ ch: 3 }), opus));
audioReject('a3_dur_zero', 'dur <= 0', raw(3, okAudio({ dur: 0 }), opus));
audioReject('a3_dur_missing', 'dur is absent', raw(3, { seq: 1, sr: 48000, ch: 2 }, opus));

writeFileSync(join(dir, 'cases.json'), JSON.stringify({ cases, audio }, null, 2) + '\n');
console.log(`wrote ${cases.length} frame cases and ${audio.length} audio cases to ${dir}`);
