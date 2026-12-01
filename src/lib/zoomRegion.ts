/**
 * Zoom-aware region streaming (T12), see docs/specs/zoom-region.md.
 *
 * A region is `[x, y, w, h]` normalized to the active monitor (0..1). The controller asks for the part of
 * the picture it shows while zoomed; the relay combines the requests of all paired controllers and tells
 * the agent, which then streams only that crop with the whole stream's pixel budget.
 */
import type { ContentBounds, ViewState } from './viewTransform';

export type RegionRect = [x: number, y: number, w: number, h: number];

/** Margin added on each side of the visible part, as a share of its size, so small pans need no new region. */
export const REGION_MARGIN = 0.15;
/** A region covering at least this share of the screen is not worth asking for. */
export const WHOLE_SCREEN_SHARE = 0.8;
/** Keep the current region while it is at most this many times the area we would ask for now. */
export const REGION_SLACK = 1.5;
/** Requests wait for a pinch or pan to settle this long. */
export const REGION_DEBOUNCE_MS = 150;

const clamp01 = (v: number) => Math.min(1, Math.max(0, v));
const area = (r: RegionRect) => r[2] * r[3];

/**
 * Validates a region from the wire: `null` for the whole screen, a clamped rect for four finite numbers with a
 * positive size that still covers something on the screen, `undefined` for anything else.
 */
export function sanitizeRegion(value: unknown): RegionRect | null | undefined {
  if (value === null) return null;
  if (!Array.isArray(value) || value.length !== 4) return undefined;
  if (!value.every((v) => typeof v === 'number' && Number.isFinite(v))) return undefined;
  const [x, y, w, h] = value as number[];
  if (w <= 0 || h <= 0) return undefined;
  if (x >= 0 && y >= 0 && x + w <= 1 && y + h <= 1) return [x, y, w, h];
  const x0 = clamp01(x);
  const y0 = clamp01(y);
  const x1 = clamp01(x + w);
  const y1 = clamp01(y + h);
  if (x1 <= x0 || y1 <= y0) return undefined;
  return [x0, y0, x1 - x0, y1 - y0];
}

/**
 * What the agent should stream for these controllers: the whole screen (`null`) unless every one of them asked
 * for a region, otherwise the bounding box of their regions.
 */
export function combineRegions(requests: Array<RegionRect | null | undefined>): RegionRect | null {
  if (requests.length === 0) return null;
  if (requests.length === 1) return requests[0] ?? null;
  let x0 = 1;
  let y0 = 1;
  let x1 = 0;
  let y1 = 0;
  for (const r of requests) {
    if (!r) return null;
    x0 = Math.min(x0, r[0]);
    y0 = Math.min(y0, r[1]);
    x1 = Math.max(x1, r[0] + r[2]);
    y1 = Math.max(y1, r[1] + r[3]);
  }
  return [x0, y0, x1 - x0, y1 - y0];
}

export function sameRegion(a: RegionRect | null | undefined, b: RegionRect | null | undefined): boolean {
  if (!a || !b) return (a ?? null) === (b ?? null);
  return a.every((v, i) => Math.abs(v - b[i]) < 1e-6);
}

/** The part of the picture the view shows, normalized to the picture (the bounds are in viewport units). */
export function visibleRegion(view: ViewState, bounds: ContentBounds): RegionRect | null {
  if (bounds.width <= 0 || bounds.height <= 0 || view.zoom <= 1) return null;
  const visible = 1 / view.zoom;
  const x0 = clamp01((view.x - bounds.left) / bounds.width);
  const y0 = clamp01((view.y - bounds.top) / bounds.height);
  const x1 = clamp01((view.x + visible - bounds.left) / bounds.width);
  const y1 = clamp01((view.y + visible - bounds.top) / bounds.height);
  if (x1 <= x0 || y1 <= y0) return null;
  return [x0, y0, x1 - x0, y1 - y0];
}

/** The visible part grown by the margin and clamped, or `null` when it would cover most of the screen. */
export function idealRegion(view: ViewState, bounds: ContentBounds): RegionRect | null {
  const v = visibleRegion(view, bounds);
  if (!v) return null;
  const mx = v[2] * REGION_MARGIN;
  const my = v[3] * REGION_MARGIN;
  const x0 = clamp01(v[0] - mx);
  const y0 = clamp01(v[1] - my);
  const x1 = clamp01(v[0] + v[2] + mx);
  const y1 = clamp01(v[1] + v[3] + my);
  const r: RegionRect = [x0, y0, x1 - x0, y1 - y0];
  return area(r) >= WHOLE_SCREEN_SHARE ? null : r;
}

function contains(outer: RegionRect, inner: RegionRect): boolean {
  const eps = 1e-6;
  return (
    inner[0] >= outer[0] - eps &&
    inner[1] >= outer[1] - eps &&
    inner[0] + inner[2] <= outer[0] + outer[2] + eps &&
    inner[1] + inner[3] <= outer[1] + outer[3] + eps
  );
}

/**
 * The region to ask for given the one already asked for: keeps `current` while the visible part stays inside it
 * and it is not much larger than needed, so pans within the margin cost nothing.
 */
export function nextRegion(view: ViewState, bounds: ContentBounds, current: RegionRect | null): RegionRect | null {
  const ideal = idealRegion(view, bounds);
  if (!ideal) return null;
  const visible = visibleRegion(view, bounds);
  if (current && visible && contains(current, visible) && area(current) <= area(ideal) * REGION_SLACK) return current;
  return ideal;
}
