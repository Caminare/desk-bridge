import { test } from 'node:test';
import assert from 'node:assert/strict';
import { AdaptiveQuality, QUALITY_LADDER, capLevelFor } from '../server/adaptiveStream.js';

test('capLevelFor picks the best level within the preset width', () => {
  assert.equal(QUALITY_LADDER[capLevelFor(1600)].maxWidth, 1600);
  assert.equal(QUALITY_LADDER[capLevelFor(1152)].maxWidth, 1152);
  assert.equal(QUALITY_LADDER[capLevelFor(854)].maxWidth, 800);
  assert.equal(QUALITY_LADDER[capLevelFor(100)].maxWidth, 640);
});

test('a keyframe that takes longer than 1.5 s to reach the controller steps down one level', () => {
  const a = new AdaptiveQuality(1152);
  const start = a.level;
  assert.equal(a.onKeyframeDelivered(1400, 1000), null, 'slow but readable: keep sharpness');
  const lvl = a.onKeyframeDelivered(1600, 2000);
  assert.ok(lvl);
  assert.equal(a.level, start + 1);
  assert.deepEqual(lvl, QUALITY_LADDER[start + 1]);
});

test('waits 3 s between step-downs so the smaller frames can take effect, and stops at the lowest level', () => {
  const a = new AdaptiveQuality(1152);
  const start = a.level;
  a.onKeyframeDelivered(2000, 0);
  assert.equal(a.onKeyframeDelivered(2000, 2900), null, 'within hold');
  assert.equal(a.level, start + 1);
  assert.ok(a.onKeyframeDelivered(2000, 3000));
  assert.equal(a.level, start + 2);
  for (let t = 6000; t < 60_000; t += 3000) a.onKeyframeDelivered(5000, t);
  assert.equal(a.level, QUALITY_LADDER.length - 1);
});

test('steps back up after two quick keyframes and 10 s without a slow one, never above the cap', () => {
  const a = new AdaptiveQuality(1152);
  a.onKeyframeDelivered(2000, 0);
  a.onKeyframeDelivered(2000, 3000);
  const low = a.level;
  assert.equal(a.onKeyframeDelivered(300, 14_000), null, 'one quick keyframe is not enough');
  assert.ok(a.onKeyframeDelivered(300, 15_000));
  assert.equal(a.level, low - 1);
  assert.equal(a.onKeyframeDelivered(300, 16_000), null, 'needs two new quick keyframes');
  assert.equal(a.onKeyframeDelivered(300, 17_000), null, 'and 10 s since the last change');
  for (let t = 30_000; t < 120_000; t += 1000) a.onKeyframeDelivered(300, t);
  assert.equal(a.level, a.cap);
});

test('a keyframe between quick and slow breaks the streak towards a step up', () => {
  const a = new AdaptiveQuality(1152);
  a.onKeyframeDelivered(2000, 0);
  const low = a.level;
  a.onKeyframeDelivered(300, 20_000);
  a.onKeyframeDelivered(900, 21_000);
  assert.equal(a.onKeyframeDelivered(300, 22_000), null);
  assert.equal(a.level, low);
  assert.ok(a.onKeyframeDelivered(300, 23_000));
});

test('setCap jumps to the new preset and restarts the hold; invalid samples are ignored', () => {
  const a = new AdaptiveQuality(1152);
  assert.equal(a.setCap(1600, 10_000).maxWidth, 1600);
  assert.equal(a.onKeyframeDelivered(2000, 11_000), null, 'give the new preset 3 s');
  assert.ok(a.onKeyframeDelivered(2000, 13_000));
  assert.equal(a.setCap(854, 20_000).maxWidth, 800);
  assert.equal(a.onKeyframeDelivered(-1, 30_000), null);
  assert.equal(a.onKeyframeDelivered(Number.NaN, 30_000), null);
});

test("a long path's own round trip is not counted against a keyframe", () => {
  // AGENTS.md: a long path has a high RTT without being congested.
  const a = new AdaptiveQuality(1152);
  assert.equal(a.onKeyframeDelivered(1900, 1000, 600), null, '1300 ms above a 600 ms baseline');
  assert.ok(a.onKeyframeDelivered(2200, 2000, 600), '1600 ms above it');
});

test('a keyframe forwarded before the last change does not count, so stale ones cannot cascade', () => {
  const a = new AdaptiveQuality(1152);
  const start = a.level;
  // Two keyframes forwarded at t=0 at the old size; acks land at 2 s and 5.5 s.
  assert.ok(a.onKeyframeDelivered(2000, 2000));
  assert.equal(a.onKeyframeDelivered(5500, 5500), null, 'forwarded before the step-down');
  assert.equal(a.level, start + 1);
});

test('the subtracted baseline is capped at 500 ms, so a congested path cannot hide behind it', () => {
  const a = new AdaptiveQuality(1152);
  assert.ok(a.onKeyframeDelivered(2100, 3000, 2000), '2100 - 500 = 1600 ms');
});

test('on a quiet screen (no keyframes) it probes one level up after 10 s', () => {
  const a = new AdaptiveQuality(1152);
  a.onKeyframeDelivered(2000, 2000);
  const low = a.level;
  assert.equal(a.onQuiet(11_000), null, 'last keyframe only 9 s ago');
  assert.ok(a.onQuiet(12_000));
  assert.equal(a.level, low - 1);
  assert.equal(a.onQuiet(13_000), null, 'never above the cap');
});

test('a failed quiet probe doubles the wait before the next one, up to 2 minutes', () => {
  const a = new AdaptiveQuality(1600);
  a.onKeyframeDelivered(2000, 2000);
  a.noteKeyframe(2000);
  let t = 12_000;
  assert.ok(a.onQuiet(t), 'first probe after 10 s');
  // The probe's resize keyframe is slow: back down.
  a.noteKeyframe(t);
  assert.ok(a.onKeyframeDelivered(2000, t + 3000));
  t += 3000;
  assert.equal(a.onQuiet(t + 19_000), null, 'waits 20 s now');
  assert.ok(a.onQuiet(t + 20_000));
  // Fails again: 40 s.
  a.noteKeyframe(t + 20_000);
  a.onKeyframeDelivered(2000, t + 23_000);
  t += 23_000;
  assert.equal(a.onQuiet(t + 39_000), null);
  assert.ok(a.onQuiet(t + 40_000));
});

test('a keyframe sent while scrolling keeps the quiet probe away', () => {
  const a = new AdaptiveQuality(1152);
  a.onKeyframeDelivered(2000, 2000);
  a.noteKeyframe(9_000);
  assert.equal(a.onQuiet(12_000), null, 'a keyframe 3 s ago: not quiet');
  assert.ok(a.onQuiet(19_000));
});
