import React, { useEffect, useRef, useState } from 'react';
import type { FrameStore } from '../../lib/frameCompositor';
import type { FrameRegion } from '../../lib/frameProtocol';
import type { ContentBounds } from '../../lib/viewTransform';

interface ZoomDetailOverlayProps {
  store: FrameStore;
  hostId: string;
  /** Where the picture sits inside the (zoom-transformed) viewport, normalized. */
  bounds: ContentBounds;
}

/**
 * Zoom-aware streaming (T12): shows the compositor's detail canvas, the zoom region at full stream
 * resolution, over the whole-monitor picture at the region's position. Lives inside the transformed
 * container, so it zooms and pans with the picture.
 */
export function ZoomDetailOverlay({ store, hostId, bounds }: ZoomDetailOverlayProps) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const [region, setRegion] = useState<FrameRegion | null>(() => store.get(hostId).region);

  useEffect(() => {
    const compositor = store.get(hostId);
    let raf = 0;
    const paint = () => {
      raf = 0;
      const canvas = canvasRef.current;
      const src = compositor.detailCanvas;
      if (!canvas || !compositor.region || src.width === 0 || src.height === 0) return;
      if (canvas.width !== src.width || canvas.height !== src.height) {
        canvas.width = src.width;
        canvas.height = src.height;
      }
      canvas.getContext('2d')?.drawImage(src, 0, 0);
    };
    const schedule = () => {
      setRegion((prev) => (sameFrameRegion(prev, compositor.region) ? prev : compositor.region));
      if (!raf) raf = requestAnimationFrame(paint);
    };
    schedule();
    const unsubscribe = compositor.subscribe(schedule);
    return () => {
      unsubscribe();
      if (raf) cancelAnimationFrame(raf);
    };
  }, [store, hostId]);

  if (!region) return null;
  const style: React.CSSProperties = {
    left: `${(bounds.left + (region.x / region.sw) * bounds.width) * 100}%`,
    top: `${(bounds.top + (region.y / region.sh) * bounds.height) * 100}%`,
    width: `${(region.w / region.sw) * bounds.width * 100}%`,
    height: `${(region.h / region.sh) * bounds.height * 100}%`,
  };
  return <canvas ref={canvasRef} aria-hidden="true" style={style} className="absolute pointer-events-none select-none" />;
}

function sameFrameRegion(a: FrameRegion | null, b: FrameRegion | null): boolean {
  if (!a || !b) return a === b;
  return a.x === b.x && a.y === b.y && a.w === b.w && a.h === b.h && a.sw === b.sw && a.sh === b.sh;
}
