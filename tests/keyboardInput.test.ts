import { test } from 'node:test';
import assert from 'node:assert/strict';
import { HeldKeys, buildChord, formatChord, parseCombo, toKeyEvent } from '../src/lib/keyboardInput.js';

test('keydown and keyup map to key events by physical code', () => {
  assert.deepEqual(toKeyEvent({ type: 'keydown', code: 'KeyA' }), { type: 'key', code: 'KeyA', down: true });
  assert.deepEqual(toKeyEvent({ type: 'keyup', code: 'Quote' }), { type: 'key', code: 'Quote', down: false });
  assert.deepEqual(toKeyEvent({ type: 'keydown', code: 'NumpadEnter' }), { type: 'key', code: 'NumpadEnter', down: true });
  assert.deepEqual(toKeyEvent({ type: 'keydown', code: 'IntlRo' }), { type: 'key', code: 'IntlRo', down: true });
});

test('auto-repeat keydowns are forwarded as extra downs', () => {
  assert.deepEqual(toKeyEvent({ type: 'keydown', code: 'Backspace', repeat: true }), {
    type: 'key',
    code: 'Backspace',
    down: true,
  });
});

test('empty, Unidentified and non-key events are ignored; legacy OS codes become Meta', () => {
  assert.equal(toKeyEvent({ type: 'keydown', code: '' }), null);
  assert.equal(toKeyEvent({ type: 'keydown', code: 'Unidentified' }), null);
  assert.equal(toKeyEvent({ type: 'keypress', code: 'KeyA' }), null);
  assert.deepEqual(toKeyEvent({ type: 'keydown', code: 'OSLeft' }), { type: 'key', code: 'MetaLeft', down: true });
});

test('held keys: ups of keys not held are dropped, release-all puts modifiers last and clears', () => {
  const held = new HeldKeys();
  assert.equal(held.record({ type: 'key', code: 'ShiftLeft', down: true }), true);
  assert.equal(held.record({ type: 'key', code: 'ControlLeft', down: true }), true);
  assert.equal(held.record({ type: 'key', code: 'KeyA', down: true }), true);
  assert.equal(held.record({ type: 'key', code: 'KeyA', down: true }), true, 'repeat');
  assert.equal(held.record({ type: 'key', code: 'ArrowLeft', down: true }), true);
  assert.equal(held.record({ type: 'key', code: 'ArrowLeft', down: false }), true);
  assert.equal(held.record({ type: 'key', code: 'KeyZ', down: false }), false, 'never went down');
  assert.equal(held.size, 3);

  assert.deepEqual(held.releaseAll(), [
    { type: 'key', code: 'KeyA', down: false },
    { type: 'key', code: 'ShiftLeft', down: false },
    { type: 'key', code: 'ControlLeft', down: false },
  ]);
  assert.equal(held.size, 0);
  assert.deepEqual(held.releaseAll(), []);
  assert.equal(held.record({ type: 'key', code: 'KeyA', down: false }), false, 'already released');
});

test('parseCombo turns combos into chords', () => {
  const cases: Array<[string, string[], string]> = [
    ['Ctrl+Shift+T', ['ctrl', 'shift'], 't'],
    ['ctrl + "', ['ctrl'], '"'],
    ['Ctrl+`', ['ctrl'], '`'],
    ['Alt+F4', ['alt'], 'F4'],
    ['F5', [], 'F5'],
    ['Ctrl++', ['ctrl'], '+'],
    ['+', [], '+'],
    ['Win+L', ['win'], 'l'],
    ['Shift+Control+esc', ['ctrl', 'shift'], 'Escape'],
    ['meta+e', ['win'], 'e'],
    ['CMD+Super+d', ['win'], 'd'],
    ['windows+d', ['win'], 'd'],
    ['Ctrl+del', ['ctrl'], 'Delete'],
    ['pgup', [], 'PageUp'],
    ['Ctrl+up', ['ctrl'], 'ArrowUp'],
    ['shift+return', ['shift'], 'Enter'],
    ['Ctrl+Space', ['ctrl'], ' '],
    ['ctrl+f12', ['ctrl'], 'F12'],
    ['Ctrl+ç', ['ctrl'], 'ç'],
    ['Ctrl+Home', ['ctrl'], 'Home'],
  ];
  for (const [text, modifiers, key] of cases) {
    assert.deepEqual(parseCombo(text), { type: 'chord', modifiers, key }, text);
  }
});

test('parseCombo rejects combos the host could not press', () => {
  for (const text of ['', '   ', 'Ctrl+', 'Ctrl+Shift', 'Foo+A', 'Ctrl++A', 'Ctrl+Foo', 'F25', 'Shift', 'Ctrl+++']) {
    assert.equal(parseCombo(text), null, JSON.stringify(text));
  }
});

test('sticky modifiers build a chord with the character as typed, in canonical order', () => {
  assert.deepEqual(buildChord(['shift', 'ctrl'], 'T'), { type: 'chord', modifiers: ['ctrl', 'shift'], key: 'T' });
  assert.deepEqual(buildChord(['ctrl', 'ctrl'], '"'), { type: 'chord', modifiers: ['ctrl'], key: '"' });
  assert.deepEqual(buildChord(['win'], 'ArrowLeft'), { type: 'chord', modifiers: ['win'], key: 'ArrowLeft' });
  assert.deepEqual(buildChord([], 'Backspace'), { type: 'chord', modifiers: [], key: 'Backspace' });
});

test('formatChord shows chords like Ctrl+Shift+T', () => {
  assert.equal(formatChord({ modifiers: ['ctrl', 'shift'], key: 't' }), 'Ctrl+Shift+T');
  assert.equal(formatChord({ modifiers: ['win'], key: 'l' }), 'Win+L');
  assert.equal(formatChord({ modifiers: ['ctrl'], key: ' ' }), 'Ctrl+Space');
  assert.equal(formatChord({ modifiers: [], key: 'Enter' }), 'Enter');
});
