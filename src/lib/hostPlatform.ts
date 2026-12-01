import type { AgentType, ChordInput, ChordModifier } from '../types/deskbridge';
import { buildChord } from './keyboardInput';

/**
 * What differs between a Windows and a Mac host in the controller (P2): the shortcut buttons, the modifier labels and
 * the host's name in hints. The wire stays the same: a Mac agent presses `win` as Command, `alt` as Option and `ctrl`
 * as Control, like a Windows keyboard plugged into a Mac.
 */
export interface HostPlatform {
  mac: boolean;
  /** "Windows" or "the Mac", for hints such as "Type text to send to Windows...". */
  name: string;
  modifierLabels: Record<ChordModifier, string>;
  shortcuts: Array<{ label: string; chord: ChordInput }>;
}

const WINDOWS: HostPlatform = {
  mac: false,
  name: 'Windows',
  modifierLabels: { ctrl: 'Ctrl', alt: 'Alt', shift: 'Shift', win: 'Win' },
  shortcuts: [
    { label: 'Win+D', chord: buildChord(['win'], 'd') },
    { label: 'Alt+Tab', chord: buildChord(['alt'], 'Tab') },
    { label: 'Copy', chord: buildChord(['ctrl'], 'c') },
    { label: 'Paste', chord: buildChord(['ctrl'], 'v') },
    { label: 'Undo', chord: buildChord(['ctrl'], 'z') },
    { label: 'Explorer', chord: buildChord(['win'], 'e') },
    { label: 'Close', chord: buildChord(['alt'], 'F4') },
    { label: 'Task Mgr', chord: buildChord(['ctrl', 'shift'], 'Escape') },
  ],
};

const MAC: HostPlatform = {
  mac: true,
  name: 'the Mac',
  modifierLabels: { ctrl: 'Control', alt: 'Option', shift: 'Shift', win: 'Cmd' },
  shortcuts: [
    { label: 'Cmd+Tab', chord: buildChord(['win'], 'Tab') },
    { label: 'Copy', chord: buildChord(['win'], 'c') },
    { label: 'Paste', chord: buildChord(['win'], 'v') },
    { label: 'Undo', chord: buildChord(['win'], 'z') },
    { label: 'Spotlight', chord: buildChord(['win'], ' ') },
    { label: 'Mission Control', chord: buildChord(['ctrl'], 'ArrowUp') },
    { label: 'Close', chord: buildChord(['win'], 'w') },
    // The agent turns Ctrl+Shift+Esc into Command+Option+Esc on a Mac.
    { label: 'Force Quit', chord: buildChord(['ctrl', 'shift'], 'Escape') },
  ],
};

export function hostPlatform(agentType: AgentType | undefined): HostPlatform {
  return agentType === 'macos-native' ? MAC : WINDOWS;
}
