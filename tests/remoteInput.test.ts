import { test } from 'node:test';
import assert from 'node:assert/strict';
import { isLockingInput, locksOnWinL } from '../src/lib/remoteInput.js';
import { parseCombo } from '../src/lib/keyboardInput.js';

test('detects the Win+L chord in its common spellings', () => {
  for (const combo of ['Win+L', 'win+l', ' Win + L ', 'Meta+L', 'Cmd+l', 'Windows+L']) {
    assert.equal(isLockingInput(parseCombo(combo)!), true, combo);
  }
  assert.equal(isLockingInput({ type: 'chord', modifiers: ['win'], key: 'l' }), true);
  assert.equal(isLockingInput({ type: 'chord', modifiers: ['win'], key: 'L' }), true);
});

test('does not flag other chords or plain typing', () => {
  for (const combo of ['Win+D', 'Ctrl+L', 'Win+Shift+L', 'L']) {
    assert.equal(isLockingInput(parseCombo(combo)!), false, combo);
  }
  assert.equal(isLockingInput({ type: 'chord', modifiers: [], key: 'l' }), false);
  assert.equal(isLockingInput({ type: 'chord', modifiers: ['ctrl'], key: 'l' }), false);
  assert.equal(isLockingInput({ type: 'chord', modifiers: ['win', 'shift'], key: 'l' }), false);
  assert.equal(isLockingInput({ type: 'text', text: 'Win+L' }), false);
  assert.equal(isLockingInput({ type: 'click', button: 'left' }), false);
});

test('detects KeyL going down while a Windows key is held', () => {
  const keyL = { type: 'key', code: 'KeyL', down: true } as const;
  assert.equal(isLockingInput(keyL, new Set(['MetaLeft'])), true);
  assert.equal(isLockingInput(keyL, new Set(['MetaRight', 'ShiftLeft'])), true);
});

test('does not flag other key events', () => {
  const keyL = { type: 'key', code: 'KeyL', down: true } as const;
  assert.equal(isLockingInput(keyL), false, 'no held keys known');
  assert.equal(isLockingInput(keyL, new Set()), false);
  assert.equal(isLockingInput(keyL, new Set(['ControlLeft'])), false);
  assert.equal(isLockingInput({ type: 'key', code: 'KeyL', down: false }, new Set(['MetaLeft'])), false);
  assert.equal(isLockingInput({ type: 'key', code: 'KeyD', down: true }, new Set(['MetaLeft'])), false);
  assert.equal(isLockingInput({ type: 'key', code: 'MetaLeft', down: true }, new Set()), false);
});

test('Win+L only warns for hosts it locks: Windows agents, not Mac agents or browser hosts (P2)', () => {
  assert.equal(locksOnWinL('windows-native'), true);
  assert.equal(locksOnWinL(undefined), true);
  assert.equal(locksOnWinL('macos-native'), false);
  assert.equal(locksOnWinL('browser-host'), false);
});
