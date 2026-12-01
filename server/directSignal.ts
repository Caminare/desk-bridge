/**
 * Direct connection (T15) signalling checks for the relay. The relay only passes WebRTC offers, answers
 * and candidates between a host and its paired controller; these helpers keep that traffic small and
 * well-formed. Spec: docs/specs/direct-connection.md.
 */

export type RtcKind = 'offer' | 'answer' | 'candidate' | 'close';

export interface RtcSignal {
  id: string;
  kind: RtcKind;
  sdp?: string;
  candidate?: string;
  mid?: string;
}

export interface IceServer {
  urls: string;
  username?: string;
  credential?: string;
}

const ID_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;
export const MAX_SDP_CHARS = 20_000;
export const MAX_CANDIDATE_CHARS = 1024;
export const MAX_MID_CHARS = 64;
export const MAX_ICE_SERVERS = 8;

/**
 * Validates one signalling message. `allowed` lists the kinds this direction may send
 * (controllers offer, agents answer). Returns undefined for anything malformed.
 */
export function sanitizeRtcSignal(payload: Record<string, unknown>, allowed: readonly RtcKind[]): RtcSignal | undefined {
  const { id, kind } = payload;
  if (typeof id !== 'string' || !ID_PATTERN.test(id)) return undefined;
  if (typeof kind !== 'string' || !(allowed as readonly string[]).includes(kind)) return undefined;
  const signal: RtcSignal = { id, kind: kind as RtcKind };
  if (kind === 'offer' || kind === 'answer') {
    if (typeof payload.sdp !== 'string' || !payload.sdp || payload.sdp.length > MAX_SDP_CHARS) return undefined;
    signal.sdp = payload.sdp;
  } else if (kind === 'candidate') {
    // An empty candidate is the end-of-candidates marker.
    if (typeof payload.candidate !== 'string' || payload.candidate.length > MAX_CANDIDATE_CHARS) return undefined;
    signal.candidate = payload.candidate;
    if (payload.mid !== undefined && payload.mid !== null) {
      if (typeof payload.mid !== 'string' || payload.mid.length > MAX_MID_CHARS) return undefined;
      signal.mid = payload.mid;
    }
  }
  return signal;
}

/**
 * Parses `DESKBRIDGE_ICE_SERVERS`: a JSON array of `{ urls, username?, credential? }` with stun:, turn: or
 * turns: URLs. Returns the valid servers (at most MAX_ICE_SERVERS) and a warning when anything was dropped.
 */
export function parseIceServers(raw: string | undefined): { servers: IceServer[]; warning?: string } {
  if (!raw || !raw.trim()) return { servers: [] };
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    return { servers: [], warning: 'DESKBRIDGE_ICE_SERVERS is not valid JSON; direct connections use host candidates only.' };
  }
  if (!Array.isArray(parsed)) {
    return { servers: [], warning: 'DESKBRIDGE_ICE_SERVERS must be a JSON array; direct connections use host candidates only.' };
  }
  const servers: IceServer[] = [];
  let dropped = 0;
  for (const item of parsed) {
    const s = item as Partial<Record<keyof IceServer, unknown>> | null;
    const ok =
      s &&
      typeof s === 'object' &&
      typeof s.urls === 'string' &&
      /^(stun|turns?):[^\s]{1,250}$/.test(s.urls) &&
      (s.username === undefined || (typeof s.username === 'string' && s.username.length <= 256)) &&
      (s.credential === undefined || (typeof s.credential === 'string' && s.credential.length <= 256));
    if (!ok || servers.length >= MAX_ICE_SERVERS) {
      dropped++;
      continue;
    }
    const server: IceServer = { urls: s.urls as string };
    if (s.username !== undefined) server.username = s.username as string;
    if (s.credential !== undefined) server.credential = s.credential as string;
    servers.push(server);
  }
  return dropped > 0
    ? { servers, warning: `DESKBRIDGE_ICE_SERVERS: ignored ${dropped} invalid or extra server(s).` }
    : { servers };
}
