export type HostStatus = 'online' | 'idle' | 'offline';

export type AgentType = 'windows-native' | 'macos-native' | 'browser-host' | 'virtual-sandbox';

export interface MonitorInfo {
  index: number;
  name: string;
  width: number;
  height: number;
  primary: boolean;
}

export interface HostProfile {
  hostId: string;
  name: string;
  groupLabel: string;
  os: string;
  screenWidth: number;
  screenHeight: number;
  pairingCode: string;
  pairingUrl?: string;
  status: HostStatus;
  lastSeen: number;
  agentType: AgentType;
  activeWindow?: string;
  cpuUsage?: number;
  memoryUsage?: number;
  connectedControllers?: number;
  /** Monitors reported by the agent (native agent only). */
  monitors?: MonitorInfo[];
  /** Index into `monitors` currently being streamed. */
  activeMonitor?: number;
  /**
   * The agent sends its cursor as `host:cursor` / `host:cursor_shape` instead of drawing it
   * into frames, so the controller must draw it.
   */
  clientCursor?: boolean;
  /** The agent can capture the PC's audio output and stream it as `0x03` packets (Listen). */
  audio?: boolean;
  /** Zoom-aware streaming (T12): the agent can stream just the part of the screen a zoomed controller shows. */
  region?: boolean;
  /** Direct connection (T15): the agent can answer a WebRTC data channel, signalled through the relay. */
  direct?: boolean;
  /** Talk (A2): the agent can play a controller's microphone into a virtual audio cable. */
  talk?: boolean;
  /** Talk (A2): the virtual cable (VB-CABLE) is installed on the PC, so Talk can be turned on. */
  talkDevice?: boolean;
  /** H.264 (T13): the agent can send `0x04` video frames once its controllers say they can decode them. */
  h264?: boolean;
}

/** Talk (A2): the relay's answer to `client:talk`, or its notice that Talk ended. */
export interface TalkState {
  hostId: string;
  on: boolean;
  /** Why Talk is off: another controller talks (`busy`), or the PC cannot take it now (`unavailable`). */
  reason?: 'busy' | 'unavailable';
}

/** An ICE server for direct connections, from the relay's DESKBRIDGE_ICE_SERVERS. */
export interface DirectIceServer {
  urls: string;
  username?: string;
  credential?: string;
}

/**
 * Cursor image sent by the agent when the shape changes. `rgba` is base64 of w*h*4 bytes,
 * straight (non-premultiplied) RGBA, rows top-down. `id` is a hash of the pixels. Sizes and the
 * hotspot are in the PC's physical pixels.
 */
export interface CursorShape {
  id: string;
  w: number;
  h: number;
  hotX: number;
  hotY: number;
  rgba: string;
}

/**
 * Cursor position normalized (0..1) on the streamed monitor. Values outside 0..1 mean the
 * cursor is on another monitor. `shape` is the id of the current `CursorShape`.
 */
export interface CursorPosition {
  x: number;
  y: number;
  visible: boolean;
  shape: string | null;
}

export type ChordModifier = 'ctrl' | 'alt' | 'shift' | 'win';

/** Key event: one physical key going down or up. `code` is `KeyboardEvent.code` (e.g. `KeyA`, `Quote`). */
export interface KeyEventInput {
  type: 'key';
  code: string;
  down: boolean;
}

/** Text input: finished text delivered as Unicode, independent of the host's layout (`\n` = Enter). */
export interface TextInput {
  type: 'text';
  text: string;
}

/**
 * Chord: modifiers plus one key, pressed and released together. `key` is a W3C named key value
 * (`Enter`, `F5`, `ArrowUp`, ...) or a single character, resolved with the host's layout.
 * `modifiers` is always sent, possibly empty.
 */
export interface ChordInput {
  type: 'chord';
  modifiers: ChordModifier[];
  key: string;
}

export type RemoteInputEvent =
  | {
      type: 'mousemove';
      x: number;
      y: number;
      relative?: boolean;
      dx?: number;
      dy?: number;
    }
  | {
      type: 'click';
      button: 'left' | 'right' | 'middle';
      double?: boolean;
      x?: number;
      y?: number;
    }
  | {
      type: 'mousedown' | 'mouseup';
      button: 'left' | 'right';
    }
  | {
      type: 'scroll';
      deltaX: number;
      deltaY: number;
    }
  | KeyEventInput
  | TextInput
  | ChordInput
  | {
      type: 'launch';
      target: string;
      args?: string;
    }
  | {
      type: 'shell';
      command: string;
    }
  | {
      type: 'clipboard';
      text: string;
    }
  | {
      type: 'quality';
      maxWidth: number;
      jpegQuality: number;
    }
  | {
      /** Switch which monitor the agent captures and maps input to. */
      type: 'monitor';
      index: number;
    };

export interface TranscribeResponse {
  text: string;
  model: string;
  warning?: string;
}

export interface ActivityLogEntry {
  id: string;
  timestamp: number;
  hostId: string;
  source: 'touch' | 'keyboard' | 'system';
  summary: string;
}
