/**
 * H.264 video (T13) on/off switch, kept in this browser so it can be turned off to compare with JPEG tiles.
 * On by default; it only matters when the browser can decode H.264 and the agent can encode it.
 */
const KEY = 'deskbridge_h264';
const listeners = new Set<(on: boolean) => void>();

export function isVideoEnabled(): boolean {
  try {
    return globalThis.localStorage?.getItem(KEY) !== 'off';
  } catch {
    return true;
  }
}

export function setVideoEnabled(on: boolean): void {
  try {
    if (on) globalThis.localStorage?.removeItem(KEY);
    else globalThis.localStorage?.setItem(KEY, 'off');
  } catch {
    /* private mode: the change still applies until reload */
  }
  for (const l of listeners) l(on);
}

export function onVideoEnabledChange(listener: (on: boolean) => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}
