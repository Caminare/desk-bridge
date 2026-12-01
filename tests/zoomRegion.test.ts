import { test } from 'node:test';
import assert from 'node:assert/strict';
import { FULL_BOUNDS, type ContentBounds } from '../src/lib/viewTransform.js';
import {
  REGION_MARGIN,
  combineRegions,
  idealRegion,
  nextRegion,
  sameRegion,
  sanitizeRegion,
  visibleRegion,
  type RegionRect,
} from '../src/lib/zoomRegion.js';

const near = (actual: RegionRect | null, expected: RegionRect | null) => {
  if (!actual || !expected) return assert.equal(actual, expected);
  actual.forEach((v, i) => assert.ok(Math.abs(v - expected[i]) < 1e-9, `${actual} ≈ ${expected}`));
};

test('sanitizeRegion accepts four finite numbers with a size, clamps to the screen, and keeps in-bounds values exact', () => {
  assert.equal(sanitizeRegion(null), null);
  assert.deepEqual(sanitizeRegion([0.2, 0.2, 0.4, 0.4]), [0.2, 0.2, 0.4, 0.4]);
  near(sanitizeRegion([0.9, -0.1, 0.2, 0.3])!, [0.9, 0, 0.1, 0.2]);
  for (const bad of [undefined, 'x', [0.1, 0.2, 0.3], [0.1, 0.2, 0.3, 0.4, 0.5], [0.1, 0.2, 0, 0.3], [0.1, 0.2, 0.3, -0.1], ['0.1', 0.2, 0.3, 0.3], [0, 0, NaN, 1], [1.2, 0, 0.5, 0.5]]) {
    assert.equal(sanitizeRegion(bad), undefined, JSON.stringify(bad));
  }
});

test('combineRegions is the whole screen unless every controller asked, then the bounding box', () => {
  assert.equal(combineRegions([]), null);
  assert.equal(combineRegions([[0.1, 0.1, 0.2, 0.2], null]), null);
  assert.equal(combineRegions([[0.1, 0.1, 0.2, 0.2], undefined]), null);
  assert.deepEqual(combineRegions([[0.1, 0.1, 0.2, 0.2]]), [0.1, 0.1, 0.2, 0.2]);
  near(combineRegions([[0.1, 0.1, 0.2, 0.2], [0.5, 0.4, 0.2, 0.2]]), [0.1, 0.1, 0.6, 0.5]);
});

test('sameRegion compares with a small tolerance and treats undefined as null', () => {
  assert.ok(sameRegion(null, undefined));
  assert.ok(sameRegion([0.1, 0.2, 0.3, 0.4], [0.1, 0.2, 0.3, 0.4 + 1e-9]));
  assert.ok(!sameRegion([0.1, 0.2, 0.3, 0.4], null));
  assert.ok(!sameRegion([0.1, 0.2, 0.3, 0.4], [0.1, 0.2, 0.3, 0.41]));
});

test('visibleRegion maps the view into picture coordinates, accounting for letterbox bars', () => {
  assert.equal(visibleRegion({ zoom: 1, x: 0, y: 0 }, FULL_BOUNDS), null, 'not zoomed');
  near(visibleRegion({ zoom: 4, x: 0.25, y: 0.5 }, FULL_BOUNDS), [0.25, 0.5, 0.25, 0.25]);
  // A 16:9 picture in a tall viewport: a band from 0.3 to 0.6 of the viewport height.
  const band: ContentBounds = { left: 0, top: 0.3, width: 1, height: 0.3 };
  near(visibleRegion({ zoom: 4, x: 0.5, y: 0.3 }, band), [0.5, 0, 0.25, 0.25 / 0.3]);
  // Panned so part of the view is off the picture: clipped to the picture.
  near(visibleRegion({ zoom: 2, x: 0.75, y: 0.75 }, FULL_BOUNDS), [0.75, 0.75, 0.25, 0.25]);
});

test('idealRegion adds the margin and gives up on regions covering most of the screen', () => {
  const m = 0.25 * REGION_MARGIN;
  near(idealRegion({ zoom: 4, x: 0.25, y: 0.5 }, FULL_BOUNDS), [0.25 - m, 0.5 - m, 0.25 + 2 * m, 0.25 + 2 * m]);
  near(idealRegion({ zoom: 4, x: 0, y: 0 }, FULL_BOUNDS), [0, 0, 0.25 + m, 0.25 + m]);
  // 1.1x zoom: 0.91 visible, plus margin, is over 80% of the screen.
  assert.equal(idealRegion({ zoom: 1.1, x: 0, y: 0 }, FULL_BOUNDS), null);
  assert.equal(idealRegion({ zoom: 1, x: 0, y: 0 }, FULL_BOUNDS), null);
});

test('nextRegion keeps the current region for pans inside it and replaces it when needed', () => {
  const first = nextRegion({ zoom: 4, x: 0.25, y: 0.25 }, FULL_BOUNDS, null)!;
  // A small pan stays inside the margin: no new region.
  assert.equal(nextRegion({ zoom: 4, x: 0.27, y: 0.26 }, FULL_BOUNDS, first), first);
  // Panning out of it asks for a new one.
  const moved = nextRegion({ zoom: 4, x: 0.5, y: 0.25 }, FULL_BOUNDS, first)!;
  assert.notEqual(moved, first);
  near(moved, idealRegion({ zoom: 4, x: 0.5, y: 0.25 }, FULL_BOUNDS));
  // Zooming further in: the old region is now far bigger than needed, so it shrinks.
  const deeper = nextRegion({ zoom: 8, x: 0.3, y: 0.3 }, FULL_BOUNDS, first)!;
  near(deeper, idealRegion({ zoom: 8, x: 0.3, y: 0.3 }, FULL_BOUNDS));
  // Zooming out to 1x goes back to the whole screen.
  assert.equal(nextRegion({ zoom: 1, x: 0, y: 0 }, FULL_BOUNDS, first), null);
});
