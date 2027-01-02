// Terrain between the cells of the simulated grid. Its pattern is invented, but the simulation decides its
// character: rock strength, soil, ice, sand and rivers (see landforms.ts). Every function here has a twin
// in shaders/terrain.ts; the camera stands on the ground that these compute, so keep them equal.

/** Longest wavelength of the added detail (m); each octave halves it. */
export const DETAIL_WAVELENGTH_M = 60_000;
export const DETAIL_OCTAVES = 15; // down to about 4 m
/** Height of each octave against the one before: real land is a little rougher than 1/2 would make it. */
export const DETAIL_GAIN = 0.54;
/** Height of the first octave, as a share of the simulated fall between neighbouring rows. */
export const DETAIL_SHARE = 0.55;
/** Height of the first octave (m) even on a plain. */
export const DETAIL_PLAIN_M = 12;
/** Detail never takes more than this share of the height above the sea, so it cannot drown land. */
export const DETAIL_LIMIT = 0.8;
/** Sideways shift by each octave, as a share of its wavelength. Makes coasts wind at every scale. */
export const DETAIL_WARP = 0.13;
/** Soil that creeps and ice that grinds wear small hills away: octaves after this one shrink by half each. */
export const SMOOTH_FROM = 2;
/** Octaves that carry dunes, about 4 to 1 km from crest to crest, and the height (m) of the largest. */
export const DUNE_FIRST = 4, DUNE_LAST = 6;
export const DUNE_HEIGHT_M = 90;
/** Rivers lie this share of the detail's height below the land around them. */
export const VALLEY_DEPTH = 0.4;
/** No valley is deeper than this many times the detail's height, and no river stands above its land. */
export const VALLEY_LIMIT = 0.9;
/** Half width of a valley: so many river widths, and so many times the detail's height (slopes near 20 degrees). */
export const VALLEY_WIDTHS = 3, VALLEY_SLOPE = 2.6;
export const PLANET_RADIUS_M = 6_371_000;

export type Vec3 = [number, number, number];

/** Waves of octave `i` per globe radius. */
export const detailFrequency = (i: number): number => (PLANET_RADIUS_M / DETAIL_WAVELENGTH_M) * 2 ** i;

/** A random slope for one corner of the noise lattice, each part from -1 to 1. Octaves count on from the planet's seed. */
function cornerSlope(x: number, y: number, z: number, octave: number): Vec3 {
  let h = (Math.imul(x, 0x8da6b343) ^ Math.imul(y, 0xd8163841) ^ Math.imul(z, 0xcb1ab31f)
    ^ Math.imul(octave + 1, 0x9e3779b9)) >>> 0;
  h = Math.imul(h ^ (h >>> 15), 0x2c1b3c6d) >>> 0;
  h = Math.imul(h ^ (h >>> 12), 0x297a2d39) >>> 0;
  h = (h ^ (h >>> 15)) >>> 0;
  return [(h & 1023) / 511.5 - 1, ((h >>> 10) & 1023) / 511.5 - 1, ((h >>> 20) & 1023) / 511.5 - 1];
}

/** Gradient noise (about -0.7 to 0.7) at a lattice cell plus a fraction, with its slope. */
export function slopeNoise(cell: Vec3, f: Vec3, octave: number): { value: number; slope: Vec3 } {
  const u = f.map((t) => t * t * t * (t * (t * 6 - 15) + 10));
  const du = f.map((t) => 30 * t * t * (t * (t - 2) + 1));
  let value = 0;
  const slope: Vec3 = [0, 0, 0];
  for (let corner = 0; corner < 8; corner++) {
    const at = [corner & 1, (corner >> 1) & 1, corner >> 2];
    const g = cornerSlope(cell[0] + at[0], cell[1] + at[1], cell[2] + at[2], octave);
    const rise = g[0] * (f[0] - at[0]) + g[1] * (f[1] - at[1]) + g[2] * (f[2] - at[2]);
    const w = at.map((a, k) => (a ? u[k] : 1 - u[k]));
    const dw = at.map((a, k) => (a ? du[k] : -du[k]));
    const weight = w[0] * w[1] * w[2];
    value += weight * rise;
    slope[0] += weight * g[0] + dw[0] * w[1] * w[2] * rise;
    slope[1] += weight * g[1] + w[0] * dw[1] * w[2] * rise;
    slope[2] += weight * g[2] + w[0] * w[1] * dw[2] * rise;
  }
  return { value, slope };
}

/** Catmull-Rom weights of four neighbours, and of their slope. */
function cubic(f: number): { w: number[]; d: number[] } {
  const f2 = f * f, f3 = f2 * f;
  return {
    w: [-0.5 * f + f2 - 0.5 * f3, 1 - 2.5 * f2 + 1.5 * f3, 0.5 * f + 2 * f2 - 1.5 * f3, -0.5 * f2 + 0.5 * f3],
    d: [-0.5 + 2 * f - 1.5 * f2, -5 * f + 4.5 * f2, 0.5 + 4 * f - 4.5 * f2, -f + 1.5 * f2],
  };
}

/** Column and row (from the south) of a direction on the grid, in cells from the first cell centre. */
export function gridPoint([x, y, z]: Vec3, size: number): [number, number] {
  return [
    (Math.atan2(z, x) / (2 * Math.PI) + 0.5) * size - 0.5,
    (Math.asin(Math.max(-1, Math.min(1, y))) / Math.PI + 0.5) * size - 0.5,
  ];
}

/** What the drawn ground is made from. Maps are row-major from the north. */
export interface TerrainMaps {
  size: number;
  heights: Float32Array;
  /** Per cell: ruggedness (128 is ordinary), smoothness and dunes, and a spare byte. */
  land?: Uint8Array;
  /** Per cell: river flow, its direction and lake depth as in the state bundle, and a spare byte. */
  water?: Uint8Array;
  /** Chooses the pattern. */
  seed?: number;
}

/** Octave number that the noise is drawn with, so that every planet has its own. */
export const seededOctave = (octave: number, seed: number): number => octave + DETAIL_OCTAVES * seed;

/** Height (m) drawn at a point of the unit sphere. Below zero is sea. */
export function drawnHeight(p: Vec3, maps: TerrainMaps): number {
  const { size, heights, seed = 0 } = maps;
  const [s0, t0] = gridPoint(p, size);
  const { rugged, smooth, dunes } = landAt(maps, s0, t0);

  // Detail first: it also shifts where the map is read.
  let detail = 0, sand = 0;
  const shift: Vec3 = [0, 0, 0];
  let gain = 1;
  for (let i = 0; i < DETAIL_OCTAVES; i++) {
    const k = detailFrequency(i);
    const q = p.map((c) => c * k);
    const cell = q.map(Math.floor) as Vec3;
    const { value, slope: g } = slopeNoise(cell, [q[0] - cell[0], q[1] - cell[1], q[2] - cell[2]], seededOctave(i, seed));
    detail += octaveGain(i, gain, smooth) * value;
    if (i >= DUNE_FIRST && i <= DUNE_LAST) sand += 2 ** (DUNE_FIRST - i) * (0.4 - 2 * Math.abs(value));
    const s = DETAIL_WARP / k; // across the slope, which cannot fold the map
    shift[0] += s * (p[1] * g[2] - p[2] * g[1]);
    shift[1] += s * (p[2] * g[0] - p[0] * g[2]);
    shift[2] += s * (p[0] * g[1] - p[1] * g[0]);
    gain *= DETAIL_GAIN;
  }

  const cosLat = Math.max(Math.hypot(p[0], p[2]), 1e-4);
  const east = (p[0] * shift[2] - p[2] * shift[0]) / cosLat;
  const north = shift[1] / cosLat; // the shift lies in the surface, so this is its whole northward part
  const s = s0 + (east / cosLat / (2 * Math.PI)) * size;
  const t = t0 + (north / Math.PI) * size;

  const col = Math.floor(s), row = Math.floor(t);
  const x = cubic(s - col), y = cubic(t - row);
  let height = 0, eastward = 0, northward = 0;
  for (let j = 0; j < 4; j++) {
    for (let i = 0; i < 4; i++) {
      const h = heights[cellIndex(size, col + i - 1, row + j - 1)];
      height += h * x.w[i] * y.w[j];
      eastward += h * x.d[i] * y.w[j];
      northward += h * x.w[i] * y.d[j];
    }
  }
  const room = DETAIL_LIMIT * Math.max(height, 0);
  const relief = detailHeight(height, eastward, northward, cosLat, rugged);
  const ground = height + relief * detail + ((DUNE_HEIGHT_M * dunes * room) / (room + DUNE_HEIGHT_M)) * sand;
  return withWater(maps, ground, height, relief, cosLat, col, row, s - col, t - row);
}

/** Height of an octave against the first. */
const octaveGain = (i: number, gain: number, smooth: number): number =>
  gain * (1 - smooth + smooth * 2 ** -Math.max(i - SMOOTH_FROM, 0));

/** Character of the land at a place on the grid, blended between cells. */
function landAt({ land, size }: TerrainMaps, s: number, t: number): { rugged: number; smooth: number; dunes: number } {
  if (land?.length !== size * size * 4) return { rugged: 1, smooth: 0, dunes: 0 };
  const col = Math.floor(s), row = Math.floor(t);
  const sum = [0, 0, 0];
  for (let k = 0; k < 4; k++) {
    const i = k & 1, j = k >> 1;
    const weight = (i ? s - col : 1 - s + col) * (j ? t - row : 1 - t + row);
    const at = cellIndex(size, col + i, row + j) * 4;
    for (let c = 0; c < 3; c++) sum[c] += weight * land[at + c];
  }
  return { rugged: sum[0] / 128, smooth: sum[1] / 255, dunes: sum[2] / 255 };
}

/** Height (m) of the first octave where the smooth land stands `height` high and falls so much per cell. */
export function detailHeight(height: number, eastward: number, northward: number, cosLat: number, rugged = 1): number {
  const fall = Math.hypot(eastward / (2 * Math.max(cosLat, 0.15)), northward);
  const room = DETAIL_LIMIT * Math.max(height, 0);
  const wanted = DETAIL_SHARE * rugged * fall + DETAIL_PLAIN_M;
  return (wanted * room) / (wanted + room + 1e-6);
}

// ── Rivers and lakes ─────────────────────────────────────────────────────────

const ramp = (from: number, to: number, x: number): number => {
  const t = Math.min(1, Math.max(0, (x - from) / (to - from)));
  return t * t * (3 - 2 * t);
};

/** Step to the neighbour that a river flows to, with rows counted from the south. */
const riverStep = (direction: number): [number, number] =>
  direction > 8 ? [0, 0] : [(direction % 3) - 1, 1 - Math.floor(direction / 3)];

/** Level (m) of a river where it crosses from one cell into the next: it never climbs. */
const crossing = (from: number, to: number): number => Math.min(from, (from + to) / 2);

/** Width (m) of a river of a given flow byte (Leopold and Maddock, 1953), drawn a little wider than it is. */
const riverWidth = (flow: number): number => 15 * 10 ** (flow / 80);

/** Cut the valleys of the rivers in a cell into the ground, and level its lakes. */
function withWater(maps: TerrainMaps, ground: number, land: number, relief: number, cosLat: number,
  col: number, row: number, x: number, y: number): number {
  const { size, heights, water } = maps;
  if (land <= 0 || water?.length !== size * size * 4) return ground;
  const metres = [2 * Math.max(cosLat, 0.02), 1].map((c) => (c * Math.PI * PLANET_RADIUS_M) / size);
  const cx = Math.floor(x + 0.5), cy = Math.floor(y + 0.5);
  const px = (x - cx) * metres[0], py = (y - cy) * metres[1];
  const cellAt = (i: number, j: number) => {
    const at = cellIndex(size, col + cx + i, row + cy + j);
    const outside = row + cy + j < 0 || row + cy + j >= size;
    return { height: heights[at], flow: outside ? 0 : water[at * 4], step: riverStep(outside ? 255 : water[at * 4 + 1]) };
  };
  const cut = (flow: number, level: number, distance: number, strength: number) => {
    const width = riverWidth(flow);
    const share = strength * (1 - ramp(0.6 * width, VALLEY_WIDTHS * width + VALLEY_SLOPE * relief, distance));
    // Levels are known at cell borders only; in between, the land has the last word.
    const bed = Math.min(Math.max(level - VALLEY_DEPTH * relief, land - VALLEY_LIMIT * relief), land);
    ground += share * (bed - ground);
  };

  const here = cellAt(0, 0), next = cellAt(...here.step);
  const end = [0.5 * here.step[0] * metres[0], 0.5 * here.step[1] * metres[1]];
  const mouth = crossing(here.height, next.height);
  for (let k = 0; k < 9; k++) {
    const i = (k % 3) - 1, j = Math.floor(k / 3) - 1;
    const there = k === 4 ? here : cellAt(i, j);
    if (there.flow === 0 || (k !== 4 && (there.step[0] !== -i || there.step[1] !== -j))) continue;
    const a = [0.5 * i * metres[0], 0.5 * j * metres[1]];
    const spring = k === 4 ? here.height : crossing(there.height, here.height);
    let before = a, nearest = Infinity, along = 0;
    for (let n = 1; n <= RIVER_PIECES; n++) {
      const s = n / RIVER_PIECES;
      const point = [0, 1].map((c) => (1 - s) ** 2 * a[c] + s * s * end[c]);
      const [d, part] = toLine(px, py, before, point);
      if (d < nearest) [nearest, along] = [d, (n - 1 + part) / RIVER_PIECES];
      before = point;
    }
    const level = (1 - along) ** 2 * spring + 2 * along * (1 - along) * Math.min(here.height, spring) + along ** 2 * mouth;
    // Valleys open out below a spring, and close where the water dries up.
    const strength = (k === 4 ? ramp(0, 0.8, along) : 1) * (here.flow === 0 ? 1 - ramp(0, 0.8, along) : 1);
    cut(there.flow + along * Math.max(here.flow - there.flow, 0), level, nearest, strength);
  }
  // Rivers that slip past a corner of this cell, between two of its neighbours.
  for (let k = 0; k < 4; k++) {
    const i = (k & 1) * 2 - 1, j = (k >> 1) * 2 - 1;
    const a = cellAt(i, 0), b = cellAt(0, j);
    const down = a.step[0] === -i && a.step[1] === j, up = b.step[0] === i && b.step[1] === -j;
    if (!down && !up) continue;
    const [from, to] = down ? [a, b] : [b, a];
    if (from.flow === 0) continue;
    const [d] = toLine(px, py, [i * metres[0], 0], [0, j * metres[1]]);
    cut(from.flow, crossing(from.height, to.height), d, 1);
  }

  // A lake is level, and covers the part of its cells that is nearer to it than to dry land.
  let share = 0, level = 0;
  for (let k = 0; k < 4; k++) {
    const i = k & 1, j = k >> 1;
    const at = cellIndex(size, col + i, row + j), depth = water[at * 4 + 2];
    if (depth === 0) continue;
    const weight = (i ? x : 1 - x) * (j ? y : 1 - y);
    share += weight;
    level += weight * (heights[at] + depth);
  }
  return share > 0 ? ground + ramp(0.35, 0.5, share) * (level / share - ground) : ground;
}

/** Straight pieces that a river's curve through a cell is measured by. */
export const RIVER_PIECES = 5;

/** Distance from a point to a line from a to b, and how far along it the nearest point lies (0 to 1). */
function toLine(x: number, y: number, a: number[], b: number[]): [number, number] {
  const ux = b[0] - a[0], uy = b[1] - a[1];
  const part = Math.min(1, Math.max(0, ((x - a[0]) * ux + (y - a[1]) * uy) / Math.max(ux * ux + uy * uy, 1e-12)));
  return [Math.hypot(x - a[0] - part * ux, y - a[1] - part * uy), part];
}

/** Index of a cell, rows counted from the south. Rows beyond a pole continue on the opposite meridian. */
function cellIndex(size: number, col: number, row: number): number {
  if (row < 0) { col += size / 2; row = -1 - row; }
  if (row >= size) { col += size / 2; row = 2 * size - 1 - row; }
  return (size - 1 - row) * size + (((col % size) + size) % size);
}
