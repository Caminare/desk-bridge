import type { AgentType, RemoteInputEvent } from '../types/deskbridge';
import { WIN_CODES } from './keyboardInput';

/**
 * True for inputs that lock the Windows session (Win+L). Once locked, the PC can't be unlocked
 * remotely: the PIN box lives on the secure desktop, which a user-session agent can't type into.
 *
 * Covers the chord Win+L (Win the only modifier) and, for key events, `KeyL` going down while a
 * Windows key is held. `heldCodes` are the key event codes the controller has sent down and not
 * yet up; without it key events are never flagged.
 */
export function isLockingInput(input: RemoteInputEvent, heldCodes?: ReadonlySet<string>): boolean {
  if (input.type === 'chord') {
    return input.key.toLowerCase() === 'l' && input.modifiers.length === 1 && input.modifiers[0] === 'win';
  }
  if (input.type === 'key') {
    if (!input.down || input.code !== 'KeyL' || !heldCodes) return false;
    for (const code of WIN_CODES) if (heldCodes.has(code)) return true;
    return false;
  }
  return false;
}

/**
 * Whether Win+L locks this host: a Windows agent does (LockWorkStation). A browser host is a demo, and a Mac agent
 * types Win+L as Cmd+L (the address bar), so neither needs the lock warning.
 */
export function locksOnWinL(agentType: AgentType | undefined): boolean {
  return agentType !== 'browser-host' && agentType !== 'macos-native';
}

export const LOCK_WARNING =
  "Lock this PC?\n\nYou won't be able to unlock it from DeskBridge: Windows doesn't let remote apps type the PIN or password on the lock screen. Someone at the PC will have to unlock it.";
