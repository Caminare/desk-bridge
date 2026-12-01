/**
 * Direct connection (T15) on/off switch, kept in this browser so it can be turned off to compare with the
 * relay path. On by default.
 */
const KEY = 'deskbridge_direct';
const listeners = new Set<(on: boolean) => void>();

export function isDirectEnabled(): boolean {
  try {
    return globalThis.localStorage?.getItem(KEY) !== 'off';
  } catch {
    return true;
  }
}

export function setDirectEnabled(on: boolean): void {
  try {
    if (on) globalThis.localStorage?.removeItem(KEY);
    else globalThis.localStorage?.setItem(KEY, 'off');
  } catch {
    /* private mode: the change still applies until reload */
  }
  for (const l of listeners) l(on);
}

export function onDirectEnabledChange(listener: (on: boolean) => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}
