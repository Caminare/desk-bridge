import { useEffect, useRef } from 'react';
import type { HostProfile } from '../types/deskbridge';
import type { ContentBounds, ViewState } from '../lib/viewTransform';
import { REGION_DEBOUNCE_MS, nextRegion, sameRegion, type RegionRect } from '../lib/zoomRegion';

/**
 * Zoom-aware streaming (T12): while zoomed on a host that supports it, asks the relay to stream just the
 * part of the screen in view (plus a margin). Waits for a pinch or pan to settle, keeps the current region
 * while the view stays inside it, and goes back to the whole screen when zoomed out, on host switch and
 * when the deck closes.
 */
export function useZoomRegion(
  host: HostProfile | null,
  view: ViewState,
  bounds: ContentBounds,
  onSetRegion: (hostId: string, rect: RegionRect | null) => void,
) {
  const sentRef = useRef<{ hostId: string; rect: RegionRect | null } | null>(null);
  const hostId = host?.hostId;
  const enabled = Boolean(host?.region) && host?.status === 'online';
  const { zoom, x, y } = view;
  const { left, top, width, height } = bounds;

  useEffect(() => {
    if (!hostId || !enabled) return;
    const timer = setTimeout(() => {
      const current = sentRef.current?.hostId === hostId ? sentRef.current.rect : null;
      const next = nextRegion({ zoom, x, y }, { left, top, width, height }, current);
      if (sameRegion(next, current)) return;
      sentRef.current = { hostId, rect: next };
      onSetRegion(hostId, next);
    }, REGION_DEBOUNCE_MS);
    return () => clearTimeout(timer);
  }, [hostId, enabled, zoom, x, y, left, top, width, height, onSetRegion]);

  useEffect(() => {
    if (!hostId || !enabled) return;
    return () => {
      const sent = sentRef.current;
      if (sent?.hostId === hostId && sent.rect) onSetRegion(hostId, null);
      sentRef.current = null;
    };
  }, [hostId, enabled, onSetRegion]);
}
