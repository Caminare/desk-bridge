/**
 * Talk (A2) defaults. They were chosen without a latency measurement on mobile data (see
 * docs/specs/talk-audio.md, "Choices made without measurements"), so they live here in one place
 * to be tuned once someone measures. The agent's jitter buffer has its own settings
 * (DESKBRIDGE_TALK_TARGET_MS and DESKBRIDGE_TALK_MAX_MS).
 */
export const TALK_DEFAULTS = {
  /** Opus bitrate for the microphone, in bits per second (mono speech). */
  bitrate: 32_000,
  /** Packet duration in ms. Opus allows 10, 20, 40 or 60; 20 balances latency and overhead. */
  frameMs: 20,
  /** Opus tuning hint: 'voip' favours speech intelligibility. */
  application: 'voip' as const,
  /** The browser's own microphone processing. Headphones are assumed, but this still helps on a loudspeaker. */
  echoCancellation: true,
  noiseSuppression: true,
  autoGainControl: true,
  /** A packet is dropped instead of sent while the relay socket has this many bytes waiting. */
  maxRelayBacklogBytes: 64 * 1024,
  /** Frames waiting in the encoder beyond this are dropped: the encoder cannot keep up. */
  maxEncodeQueue: 10,
} as const;

/** Where to get the virtual cable the agent plays into. */
export const VB_CABLE_URL = 'https://vb-audio.com/Cable/';
