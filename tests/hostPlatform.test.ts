import assert from 'node:assert/strict';
import { test } from 'node:test';
import { hostPlatform } from '../src/lib/hostPlatform';

test('Windows hosts keep the Windows shortcuts and labels', () => {
  const p = hostPlatform('windows-native');
  assert.equal(p.mac, false);
  assert.equal(p.modifierLabels.win, 'Win');
  assert.ok(p.shortcuts.some((s) => s.label === 'Win+D'));
  assert.deepEqual(hostPlatform(undefined), p);
});

test('Mac hosts get Command shortcuts and Mac modifier names', () => {
  const p = hostPlatform('macos-native');
  assert.equal(p.mac, true);
  assert.deepEqual(p.modifierLabels, { ctrl: 'Control', alt: 'Option', shift: 'Shift', win: 'Cmd' });
  const copy = p.shortcuts.find((s) => s.label === 'Copy')!;
  assert.deepEqual(copy.chord, { type: 'chord', modifiers: ['win'], key: 'c' });
  assert.ok(!p.shortcuts.some((s) => s.label.includes('Win')));
});
