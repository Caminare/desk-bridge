import type { ChordInput, ChordModifier, KeyEventInput } from '../types/deskbridge';

/**
 * Keyboard input model on the controller side (see docs/specs/keyboard-input.md). DOM-free so it
 * can be unit-tested: the physical keyboard becomes key events, the combo box, shortcut buttons
 * and sticky modifiers become chords.
 *
 * Space in a chord is sent as the W3C key value `' '` (a single character), never as `Space`.
 */

/** Canonical modifier order, used for chords and when displaying them. */
const MODIFIER_ORDER: readonly ChordModifier[] = ['ctrl', 'alt', 'shift', 'win'];

const MODIFIER_ALIASES: Record<string, ChordModifier> = {
  ctrl: 'ctrl',
  control: 'ctrl',
  alt: 'alt',
  shift: 'shift',
  win: 'win',
  windows: 'win',
  meta: 'win',
  cmd: 'win',
  super: 'win',
};

/** Modifier `KeyboardEvent.code`s, released last by `HeldKeys.releaseAll`. */
const MODIFIER_CODES = new Set([
  'ControlLeft',
  'ControlRight',
  'ShiftLeft',
  'ShiftRight',
  'AltLeft',
  'AltRight',
  'MetaLeft',
  'MetaRight',
]);

export const WIN_CODES: ReadonlySet<string> = new Set(['MetaLeft', 'MetaRight']);

/** Older Firefox reports the Windows keys as `OSLeft`/`OSRight`. */
const LEGACY_CODES: Record<string, string> = { OSLeft: 'MetaLeft', OSRight: 'MetaRight' };

/** The parts of a `KeyboardEvent` the mapping needs. */
export interface KeyboardEventLike {
  type: string;
  code: string;
  repeat?: boolean;
}

/**
 * Maps a `keydown`/`keyup` to a key event, or null when there is nothing to send (empty or
 * `Unidentified` code, other event types). Auto-repeat `keydown`s map to another down, because
 * injected keys don't auto-repeat on Windows.
 */
export function toKeyEvent(e: KeyboardEventLike): KeyEventInput | null {
  if (e.type !== 'keydown' && e.type !== 'keyup') return null;
  const raw = typeof e.code === 'string' ? e.code.trim() : '';
  if (!raw || raw === 'Unidentified') return null;
  const code = LEGACY_CODES[raw] ?? raw;
  return { type: 'key', code, down: e.type === 'keydown' };
}

/** Keys the controller has sent down and not yet up, so they can be released on blur and the like. */
export class HeldKeys {
  private held = new Set<string>();

  get codes(): ReadonlySet<string> {
    return this.held;
  }

  get size(): number {
    return this.held.size;
  }

  /**
   * Records a key event about to be sent. Returns false for an up of a key that isn't held
   * (pressed before capture started, or already released by `releaseAll`): nothing to send.
   */
  record(event: KeyEventInput): boolean {
    if (event.down) {
      this.held.add(event.code);
      return true;
    }
    return this.held.delete(event.code);
  }

  /** `down: false` for every held key, modifiers last, and forgets them. */
  releaseAll(): KeyEventInput[] {
    const codes = [...this.held];
    this.held.clear();
    const keys = codes.filter((c) => !MODIFIER_CODES.has(c));
    const mods = codes.filter((c) => MODIFIER_CODES.has(c));
    return [...keys, ...mods].map((code): KeyEventInput => ({ type: 'key', code, down: false }));
  }
}

/** Lower-case alias → W3C named key value. */
const NAMED_KEYS: Record<string, string> = {
  enter: 'Enter',
  return: 'Enter',
  tab: 'Tab',
  esc: 'Escape',
  escape: 'Escape',
  backspace: 'Backspace',
  bksp: 'Backspace',
  delete: 'Delete',
  del: 'Delete',
  insert: 'Insert',
  ins: 'Insert',
  home: 'Home',
  end: 'End',
  pageup: 'PageUp',
  pgup: 'PageUp',
  pagedown: 'PageDown',
  pgdn: 'PageDown',
  pgdown: 'PageDown',
  up: 'ArrowUp',
  arrowup: 'ArrowUp',
  down: 'ArrowDown',
  arrowdown: 'ArrowDown',
  left: 'ArrowLeft',
  arrowleft: 'ArrowLeft',
  right: 'ArrowRight',
  arrowright: 'ArrowRight',
  space: ' ',
  spacebar: ' ',
  printscreen: 'PrintScreen',
  prtsc: 'PrintScreen',
  prtscn: 'PrintScreen',
  pause: 'Pause',
  capslock: 'CapsLock',
  numlock: 'NumLock',
  scrolllock: 'ScrollLock',
  contextmenu: 'ContextMenu',
  menu: 'ContextMenu',
  apps: 'ContextMenu',
};

function normalizeKey(raw: string): string | null {
  if ([...raw].length === 1) {
    // Shortcut notation names the key, so `Ctrl+T` means the T key, not a capital T (which the
    // host would turn into Ctrl+Shift+T). Other characters stay as typed.
    return /^[A-Z]$/.test(raw) ? raw.toLowerCase() : raw;
  }
  const lower = raw.toLowerCase();
  const fn = /^f([1-9]|1\d|2[0-4])$/.exec(lower);
  if (fn) return `F${fn[1]}`;
  return NAMED_KEYS[lower] ?? null;
}

/** Puts modifiers in canonical order without duplicates. */
function orderModifiers(modifiers: Iterable<ChordModifier>): ChordModifier[] {
  const set = new Set(modifiers);
  return MODIFIER_ORDER.filter((m) => set.has(m));
}

/** A chord from sticky modifiers (or none) and a named key or a character as typed. */
export function buildChord(modifiers: Iterable<ChordModifier>, key: string): ChordInput {
  return { type: 'chord', modifiers: orderModifiers(modifiers), key };
}

/**
 * Parses a combo such as `Ctrl+Shift+T`, `ctrl + "`, ``Ctrl+` ``, `Alt+F4`, `F5`, `Ctrl++` or
 * `Win+L` into a chord. Modifier aliases (control, meta, cmd, windows, super) are
 * case-insensitive; named keys are normalized (esc → Escape, pgup → PageUp, space → ' ', ...).
 * Returns null for anything the host couldn't press: no key, a modifier as the key, an unknown
 * modifier or named key.
 */
export function parseCombo(text: string): ChordInput | null {
  const s = text.replace(/\s+/g, '');
  if (!s) return null;

  let modifierPart: string;
  let rawKey: string;
  if (s === '+') {
    modifierPart = '';
    rawKey = '+';
  } else if (s.endsWith('++')) {
    modifierPart = s.slice(0, -2);
    rawKey = '+';
  } else {
    const idx = s.lastIndexOf('+');
    modifierPart = idx === -1 ? '' : s.slice(0, idx);
    rawKey = s.slice(idx + 1);
  }
  if (!rawKey || MODIFIER_ALIASES[rawKey.toLowerCase()]) return null;

  const modifiers: ChordModifier[] = [];
  if (modifierPart) {
    for (const part of modifierPart.split('+')) {
      const mod = MODIFIER_ALIASES[part.toLowerCase()];
      if (!mod) return null;
      modifiers.push(mod);
    }
  }

  const key = normalizeKey(rawKey);
  if (key === null) return null;
  return buildChord(modifiers, key);
}

const MODIFIER_LABELS: Record<ChordModifier, string> = { ctrl: 'Ctrl', alt: 'Alt', shift: 'Shift', win: 'Win' };

/** Display form, e.g. `Ctrl+Shift+T`, `Win+L`, `Ctrl+Space`. */
export function formatChord(chord: Pick<ChordInput, 'modifiers' | 'key'>): string {
  const key = chord.key === ' ' ? 'Space' : /^[a-z]$/.test(chord.key) ? chord.key.toUpperCase() : chord.key;
  return [...orderModifiers(chord.modifiers).map((m) => MODIFIER_LABELS[m]), key].join('+');
}
