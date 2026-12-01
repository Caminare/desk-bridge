import { test } from 'node:test';
import assert from 'node:assert/strict';
import { JitterBuffer, chunkTimestampUs, seqDelta, type ScheduleResult } from '../src/lib/audioPlayback.js';

const at = (r: ScheduleResult) => {
  assert.equal(r.action, 'play', JSON.stringify(r));
  return (r as { at: number }).at;
};

test('seqDelta handles uint32 wrap', () => {
  assert.equal(seqDelta(5, 6), 1);
  assert.equal(seqDelta(6, 5), -1);
  assert.equal(seqDelta(0xffffffff, 0), 1);
  assert.equal(seqDelta(0xfffffffe, 1), 3);
  assert.equal(seqDelta(0, 0xffffffff), -1);
  assert.equal(seqDelta(7, 7), 0);
});

test('chunk timestamps are seq * dur in µs', () => {
  assert.equal(chunkTimestampUs(0, 20), 0);
  assert.equal(chunkTimestampUs(7, 20), 140_000);
  assert.equal(chunkTimestampUs(0xffffffff, 20), 0xffffffff * 20_000);
});

test('starts at the target and schedules contiguous packets back to back', () => {
  const jb = new JitterBuffer();
  assert.deepEqual(jb.schedule(1, 20, 1000), { action: 'play', at: 1080, restarted: true });
  assert.deepEqual(jb.schedule(2, 20, 1020), { action: 'play', at: 1100, restarted: false });
  assert.deepEqual(jb.schedule(3, 20, 1040), { action: 'play', at: 1120, restarted: false });
  assert.equal(jb.queuedMs(1040), 100);
  const s = jb.stats(1040);
  assert.deepEqual([s.played, s.late, s.dropped, s.lost], [3, 0, 0, 0]);
});

test('steady arrival keeps the queue near the target', () => {
  const jb = new JitterBuffer();
  for (let i = 0; i < 500; i++) at(jb.schedule(i, 20, i * 20));
  assert.equal(jb.queuedMs(499 * 20), 100, 'target plus the packet just queued');
  assert.equal(jb.stats(0).late, 0);
});

test('a late packet after the queue ran dry is counted and restarts at the target', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(1, 20, 0)); // plays 80..100
  // Network stall: packet 2 arrives at 150 ms, after the queue ran dry at 100 ms.
  const r = jb.schedule(2, 20, 150);
  assert.deepEqual(r, { action: 'play', at: 230, restarted: true });
  assert.equal(jb.stats(150).late, 1);
});

test('a packet that would start less than the minimum lead ahead counts as late', () => {
  const jb = new JitterBuffer({ minLeadMs: 5 });
  at(jb.schedule(1, 20, 0)); // next slot 100
  assert.deepEqual(jb.schedule(2, 20, 97), { action: 'play', at: 177, restarted: true });
  assert.equal(jb.stats(97).late, 1);
});

test('after silence (nothing sent for a while) playback restarts at the target without counting', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(1, 20, 0));
  at(jb.schedule(2, 20, 20)); // queue empties at 120
  // 5 s of silence: the agent sent nothing. Its seq may or may not have advanced.
  assert.deepEqual(jb.schedule(3, 20, 5000), { action: 'play', at: 5080, restarted: true });
  assert.deepEqual(jb.schedule(900, 20, 10000), { action: 'play', at: 10080, restarted: true });
  const s = jb.stats(10000);
  assert.deepEqual([s.late, s.lost, s.dropped], [0, 0, 0]);
});

test('more than 300 ms queued drops packets until back at the target', () => {
  const jb = new JitterBuffer();
  // A burst after a stall: 20 packets arrive at once.
  let seq = 0;
  const results = Array.from({ length: 20 }, () => jb.schedule(seq++, 20, 1000));
  const played = results.filter((r) => r.action === 'play').length;
  // 80 ms target + packets until more than 300 ms is queued, then drops.
  assert.equal(played, 12, 'queued up to 80 + 12 * 20 = 320 ms');
  assert.ok(results.slice(12).every((r) => r.action === 'drop' && r.reason === 'overflow'));
  assert.equal(jb.stats(1000).dropped, 8);

  // Still draining at 1100 (queue 220 ms > target): dropped, although under 300 ms.
  assert.deepEqual(jb.schedule(seq++, 20, 1100), { action: 'drop', reason: 'overflow' });
  // At 1260 the queue is 60 ms: back at the target, appended without a gap.
  assert.deepEqual(jb.schedule(seq++, 20, 1260), { action: 'play', at: 1320, restarted: false });
  // Normal again below 300 ms.
  assert.equal(jb.schedule(seq++, 20, 1270).action, 'play');
  assert.equal(jb.stats(1270).dropped, 9);
  assert.equal(jb.stats(1270).lost, 0, 'dropped packets are not lost');
});

test('a seq gap counts lost packets and restarts at the target when the queue is short', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(10, 20, 0)); // 80..100
  at(jb.schedule(11, 20, 20)); // 100..120, queue 100 at t=20
  // 12..14 lost; 15 arrives at 80 with 40 ms queued (< target): restart at 160.
  assert.deepEqual(jb.schedule(15, 20, 80), { action: 'play', at: 160, restarted: true });
  const s = jb.stats(80);
  assert.equal(s.lost, 3);
  assert.equal(s.late, 0, 'a gap is loss, not lateness');
});

test('a seq gap with plenty queued keeps appending', () => {
  const jb = new JitterBuffer();
  for (let i = 0; i < 6; i++) at(jb.schedule(i, 20, 0)); // queue 80 + 120 = 200 ms
  assert.deepEqual(jb.schedule(8, 20, 0), { action: 'play', at: 200, restarted: false });
  assert.equal(jb.stats(0).lost, 2);
});

test('seq gaps across the uint32 wrap', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(0xfffffffe, 20, 0));
  at(jb.schedule(0xffffffff, 20, 20));
  assert.deepEqual(jb.schedule(0, 20, 40), { action: 'play', at: 120, restarted: false }, 'wrap is contiguous');
  at(jb.schedule(2, 20, 60));
  assert.equal(jb.stats(60).lost, 1);
});

test('duplicate and reordered packets are dropped as stale', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(5, 20, 0));
  at(jb.schedule(6, 20, 20));
  assert.deepEqual(jb.schedule(6, 20, 25), { action: 'drop', reason: 'stale' });
  assert.deepEqual(jb.schedule(4, 20, 30), { action: 'drop', reason: 'stale' });
  assert.equal(jb.stats(30).stale, 2);
  assert.equal(jb.schedule(7, 20, 40).action, 'play');
});

test('a restarted agent (seq far back or far ahead) is a fresh sequence, not loss', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(5000, 20, 0));
  at(jb.schedule(5001, 20, 20));
  assert.equal(jb.schedule(0, 20, 40).action, 'play', 'seq reset to 0');
  assert.equal(jb.schedule(1, 20, 60).action, 'play');
  assert.equal(jb.schedule(1_000_000, 20, 80).action, 'play');
  assert.equal(jb.stats(80).lost, 0);
  assert.equal(jb.stats(80).stale, 0);
});

test('reset forgets the timeline but keeps counters', () => {
  const jb = new JitterBuffer();
  at(jb.schedule(1, 20, 0));
  at(jb.schedule(2, 20, 20));
  jb.reset();
  assert.equal(jb.queuedMs(20), 0);
  // An older seq is accepted after a reset (a new stream), and starts at the target.
  assert.deepEqual(jb.schedule(1, 20, 30), { action: 'play', at: 110, restarted: true });
  assert.equal(jb.stats(30).played, 3);
  assert.equal(jb.stats(30).stale, 0);
});

test('target and limits are configurable', () => {
  const jb = new JitterBuffer({ targetMs: 40, maxQueuedMs: 100 });
  assert.equal(at(jb.schedule(1, 10, 0)), 40);
  for (let i = 2; i <= 8; i++) jb.schedule(i, 10, 0); // queue 50 .. 110
  assert.equal(jb.schedule(9, 10, 0).action, 'drop');
});
