// Terrain between the cells of the simulated grid, for display only. Every function here has a twin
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
export const PLANET_RADIUS_M = 6_371_000;

export type Vec3 = [number, number, number];

/** Waves of octave `i` per globe radius. */
export const detailFrequency = (i: number): number => (PLANET_RADIUS_M / DETAIL_WAVELENGTH_M) * 2 ** i;

/** A random slope for one corner of the noise lattice, each part from -1 to 1. */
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

/** Height (m) drawn at a point of the unit sphere. Below zero is sea. */
export function drawnHeight(p: Vec3, map: Float32Array, size: number): number {
  // Detail first: it also shifts where the map is read.
  let detail = 0;
  const shift: Vec3 = [0, 0, 0];
  let gain = 1;
  for (let i = 0; i < DETAIL_OCTAVES; i++) {
    const k = detailFrequency(i);
    const q = p.map((c) => c * k);
    const cell = q.map(Math.floor) as Vec3;
    const { value, slope: g } = slopeNoise(cell, [q[0] - cell[0], q[1] - cell[1], q[2] - cell[2]], i);
    detail += gain * value;
    const s = DETAIL_WARP / k; // across the slope, which cannot fold the map
    shift[0] += s * (p[1] * g[2] - p[2] * g[1]);
    shift[1] += s * (p[2] * g[0] - p[0] * g[2]);
    shift[2] += s * (p[0] * g[1] - p[1] * g[0]);
    gain *= DETAIL_GAIN;
  }

  const cosLat = Math.max(Math.hypot(p[0], p[2]), 1e-4);
  const east = (p[0] * shift[2] - p[2] * shift[0]) / cosLat;
  const north = shift[1] / cosLat; // the shift lies in the surface, so this is its whole northward part
  const [s0, t0] = gridPoint(p, size);
  const s = s0 + (east / cosLat / (2 * Math.PI)) * size;
  const t = t0 + (north / Math.PI) * size;

  const col = Math.floor(s), row = Math.floor(t);
  const x = cubic(s - col), y = cubic(t - row);
  let height = 0, eastward = 0, northward = 0;
  for (let j = 0; j < 4; j++) {
    for (let i = 0; i < 4; i++) {
      const h = mapHeight(map, size, col + i - 1, row + j - 1);
      height += h * x.w[i] * y.w[j];
      eastward += h * x.d[i] * y.w[j];
      northward += h * x.w[i] * y.d[j];
    }
  }
  return height + detailHeight(height, eastward, northward, cosLat) * detail;
}

/** Height (m) of the first octave where the smooth land stands `height` high and falls so much per cell. */
export function detailHeight(height: number, eastward: number, northward: number, cosLat: number): number {
  const fall = Math.hypot(eastward / (2 * Math.max(cosLat, 0.15)), northward);
  const room = DETAIL_LIMIT * Math.max(height, 0);
  const wanted = DETAIL_SHARE * fall + DETAIL_PLAIN_M;
  return (wanted * room) / (wanted + room + 1e-6);
}

/** Cell of the map, rows counted from the south. Rows beyond a pole continue on the opposite meridian. */
function mapHeight(map: Float32Array, size: number, col: number, row: number): number {
  if (row < 0) { col += size / 2; row = -1 - row; }
  if (row >= size) { col += size / 2; row = 2 * size - 1 - row; }
  return map[(size - 1 - row) * size + (((col % size) + size) % size)];
}
