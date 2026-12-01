import { test } from 'node:test';
import assert from 'node:assert/strict';
import type { StreamStats } from '../src/lib/frameCompositor.js';
import { buildStatsRows, codecLabel, listenLatencyMs } from '../src/lib/streamStatsRows.js';
import type { ListenStats } from '../src/lib/audioPlayback.js';

const base: StreamStats = { fps: 7, kbpsIn: 690, decodeMs: 1.4, queued: 0, width: 911, height: 569, keyframes: 0, skipped: 0 };

const agent = {
  sfps: 4,
  rtt: 247,
  brtt: 242,
  cap: 73.2,
  cm: 'fast',
  sm: 'coc',
  caps: 73.2,
  capc: 18.4,
  dif: 2.1,
  tick: 80.5,
  cfps: 11.8,
  pfps: 9,
  same: 0,
  drop: 5,
  rd: 0.5,
  kf: 3,
  kr: 'big',
  age: 120,
  snd: 4,
  lps: 210,
  kreq: 0,
};

const value = (rows: [string, string][], label: string) => rows.find(([k]) => k === label)?.[1];

test('basic rows without agent stats', () => {
  const rows = buildStatsRows(base, true);
  assert.deepEqual(rows.map(([k]) => k), ['FPS', 'Down', 'Decode', 'Size']);
  assert.equal(value(rows, 'Down'), '0.69 Mbps');
  assert.equal(value(rows, 'Size'), '911×569');
});

test('detailed rows explain the capture-to-send gap', () => {
  const rows = buildStatsRows({ ...base, agent }, true);
  assert.equal(value(rows, 'Queue'), '5 ms');
  assert.equal(value(rows, 'Scaling'), 'coarse');
  assert.equal(value(rows, 'Cap smooth'), '73.2 ms');
  assert.equal(value(rows, 'Cap coarse'), '18.4 ms');
  assert.equal(value(rows, 'Captures'), '11.8/s');
  assert.equal(value(rows, 'Dropped'), '5.0/s');
  assert.equal(value(rows, 'Keyframes'), '3.0/s (>50%)');
  assert.equal(value(rows, 'Mailbox'), '120 ms');
  assert.equal(value(rows, 'Agent loop'), '210/s');
});

test('compact rows (fullscreen overlay) leave out the diagnostics', () => {
  const rows = buildStatsRows({ ...base, agent }, false);
  assert.equal(value(rows, 'Agent FPS'), '4.0');
  assert.equal(value(rows, 'Scaling'), undefined);
  assert.equal(value(rows, 'Dropped'), undefined);
});

test('missing diagnostics from an older agent show as dashes', () => {
  const rows = buildStatsRows({ ...base, agent: { sfps: 4, cap: 60 } }, true);
  assert.equal(value(rows, 'Scaling'), '–');
  assert.equal(value(rows, 'Cap coarse'), '–');
  assert.equal(value(rows, 'Keyframes'), '–');
});

test('labels are unique (they are React keys)', () => {
  const rows = buildStatsRows({ ...base, queued: 3, skipped: 2, agent }, true);
  const labels = rows.map(([k]) => k);
  assert.equal(new Set(labels).size, labels.length);
});

const listening: ListenStats = { queuedMs: 84.4, late: 2, dropped: 5, lost: 1, stale: 0, played: 900, outputMs: 21.3, decodeErrors: 0 };

test('Listen rows: queued audio, late/dropped and latency from half the frame RTT', () => {
  const rows = buildStatsRows({ ...base, agent }, false, listening);
  assert.equal(value(rows, 'Audio buf'), '84 ms');
  assert.equal(value(rows, 'Audio late/drop'), '2/5');
  assert.equal(value(rows, 'Audio latency'), '208 ms', '247 / 2 + 84.4');
  assert.equal(value(rows, 'Audio lost'), undefined, 'compact overlay');

  const detailed = buildStatsRows({ ...base, agent }, true, listening);
  assert.equal(value(detailed, 'Audio lost'), '1');
  assert.equal(value(detailed, 'Audio out'), '21 ms');
  assert.equal(value(detailed, 'Audio errors'), undefined);
});

test('Listen rows are absent when not listening, and latency waits for an RTT', () => {
  assert.equal(value(buildStatsRows({ ...base, agent }, true), 'Audio buf'), undefined);
  assert.equal(value(buildStatsRows({ ...base, agent }, true, null), 'Audio buf'), undefined);
  assert.equal(value(buildStatsRows(base, false, listening), 'Audio latency'), '–');
  assert.equal(listenLatencyMs(undefined, 80), undefined);
  assert.equal(listenLatencyMs(100, 80), 130);
});

test('a zoom region adds its detail row', () => {
  const rows = buildStatsRows({ ...base, detail: { width: 1152, height: 648, gain: 2.2 } }, false);
  assert.deepEqual(rows.find(([l]) => l === 'Zoom detail'), ['Zoom detail', '1152×648 (2.2×)']);
  assert.equal(buildStatsRows(base, false).some(([l]) => l === 'Zoom detail'), false);
});

test('a direct-capable host shows its path', () => {
  const label = (s: typeof base) => buildStatsRows(s, false).find(([l]) => l === 'Path')?.[1];
  assert.equal(label({ ...base, path: 'direct' }), 'Direct');
  assert.equal(label({ ...base, path: 'relay' }), 'Relay');
  assert.equal(label(base), undefined);
});

test('a Talk row shows sent and dropped packets while talking', () => {
  assert.equal(value(buildStatsRows(base, false, null, { sent: 250, dropped: 3 }), 'Talk sent/drop'), '250/3');
  assert.equal(value(buildStatsRows(base, false, null, null), 'Talk sent/drop'), undefined);
});

test('codec rows: JPEG tiles, or H.264 with the encoder and its target rate', () => {
  assert.equal(codecLabel(undefined, undefined), '–');
  assert.equal(codecLabel('JPEG', undefined), 'JPEG');
  assert.equal(codecLabel('avc1.42C028', 'hw'), 'H.264 42C028 (hardware)');
  assert.equal(codecLabel('avc1.42C028', 'sw'), 'H.264 42C028 (software)');
  assert.equal(codecLabel('avc1.42C028', undefined), 'H.264 42C028');

  const jpeg = new Map(buildStatsRows({ ...base, codec: 'JPEG' }, false));
  assert.equal(jpeg.get('Codec'), 'JPEG');
  assert.equal(jpeg.has('Video rate'), false);
  const video = new Map(buildStatsRows({ ...base, codec: 'avc1.42C028', agent: { ve: 'hw', vb: 3456 } }, false));
  assert.equal(video.get('Codec'), 'H.264 42C028 (hardware)');
  assert.equal(video.get('Video rate'), '3.5 Mbps');
  assert.equal(new Map(buildStatsRows(base, false)).has('Codec'), false, 'no frame yet');
});
