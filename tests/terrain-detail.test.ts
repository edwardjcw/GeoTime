import { describe, expect, it } from 'vitest';
import * as THREE from 'three';
import { detailHeight, drawnHeight, slopeNoise, type Vec3 } from '../src/render/terrain-detail';
import { DISPLACEMENT_SCALE, ringGeometry, ViewMesh } from '../src/render/view-mesh';

const SIZE = 64;
const at = (lat: number, lon: number): Vec3 => {
  const a = (lat * Math.PI) / 180, o = (lon * Math.PI) / 180;
  return [Math.cos(a) * Math.cos(o), Math.sin(a), Math.cos(a) * Math.sin(o)];
};
const map = (height: (row: number, col: number) => number) =>
  Float32Array.from({ length: SIZE * SIZE }, (_, i) => height(Math.floor(i / SIZE), i % SIZE));
const places = Array.from({ length: 400 }, (_, i) => at(-80 + (i * 37) % 160, -180 + (i * 101.3) % 360));

describe('terrain detail', () => {
  it('reports the true slope of its noise', () => {
    for (let i = 0; i < 50; i++) {
      const f: Vec3 = [(i * 0.37) % 0.99, (i * 0.61) % 0.99, (i * 0.83) % 0.99];
      const { value, slope } = slopeNoise([i, -i, 3], f, 2);
      for (let axis = 0; axis < 3; axis++) {
        const g = [...f] as Vec3;
        g[axis] += 1e-6;
        expect((slopeNoise([i, -i, 3], g, 2).value - value) / 1e-6).toBeCloseTo(slope[axis], 3);
      }
    }
  });

  it('never drowns land nor raises the sea', () => {
    const coast = map((row, col) => 900 * Math.sin(row * 0.4) * Math.cos(col * 0.3));
    for (const p of places) expect(Math.abs(drawnHeight(p, { heights: coast, size: SIZE }))).toBeLessThan(2500);
    const plain = map(() => 5), sea = map(() => -5);
    for (const p of places) {
      expect(drawnHeight(p, { heights: plain, size: SIZE })).toBeGreaterThan(0);
      expect(drawnHeight(p, { heights: sea, size: SIZE })).toBeCloseTo(-5);
    }
  });

  it('roughens mountains more than plains', () => {
    expect(detailHeight(2000, 0, 800, 1)).toBeGreaterThan(10 * detailHeight(2000, 0, 0, 1));
  });

  it('has no seam at the date line or jump at any scale', () => {
    const hills = map((row, col) => 1000 + 500 * Math.sin(row * 0.5) * Math.cos((2 * Math.PI * col) / SIZE * 3));
    for (let lat = -60; lat <= 60; lat += 7) {
      const west = drawnHeight(at(lat, 179.9999999), { heights: hills, size: SIZE }), east = drawnHeight(at(lat, -179.9999999), { heights: hills, size: SIZE });
      expect(Math.abs(west - east)).toBeLessThan(0.5);
    }
  });
});

describe('terrain that follows the simulation', () => {
  const size = 512;
  const cells = (rgba: number[]) => Uint8Array.from({ length: size * size * 4 }, (_, i) => rgba[i % 4]);
  const hills = Float32Array.from({ length: size * size }, (_, i) => 1200 + 300 * Math.sin(Math.floor(i / size)));
  const roughness = (land?: Uint8Array, seed = 0) => {
    let sum = 0;
    for (const p of places.slice(0, 200)) {
      // Bends, not slopes: those of the wide hills are the same everywhere.
      const beside = (step: number) => {
        const r = Math.hypot(p[0], p[1] + step, p[2]);
        return drawnHeight([p[0] / r, (p[1] + step) / r, p[2] / r], { heights: hills, size, land, seed });
      };
      sum += Math.abs(beside(2e-5) + beside(-2e-5) - 2 * beside(0));
    }
    return sum / 200;
  };

  it('is rough on hard rock and smooth under ice', () => {
    const plain = roughness(cells([128, 0, 0, 255]));
    expect(plain).toBeCloseTo(roughness(), 6);
    expect(roughness(cells([180, 0, 0, 255]))).toBeGreaterThan(1.05 * plain);
    expect(roughness(cells([128, 230, 0, 255]))).toBeLessThan(0.6 * plain);
  });

  it('differs from planet to planet', () => {
    const p = at(20, 30);
    expect(drawnHeight(p, { heights: hills, size, seed: 1 })).not.toBeCloseTo(drawnHeight(p, { heights: hills, size, seed: 2 }), 1);
  });

  describe('rivers', () => {
    // A plain that falls to the south, with one river down its middle and a lake beside it.
    const n = 64, col = 20;
    const heights = Float32Array.from({ length: n * n }, (_, i) => 3000 - 40 * Math.floor(i / n));
    const water = new Uint8Array(n * n * 4).map((_, i) => (i % 4 === 1 ? 255 : 0));
    for (let row = 20; row < 44; row++) water.set([100 + row, 7, 0, 255], (row * n + col) * 4);
    for (const i of [30 * n + 40, 30 * n + 41, 31 * n + 40, 31 * n + 41]) water[i * 4 + 2] = i < 31 * n ? 20 : 60;
    const maps = { heights, water, size: n }, dry = { heights, size: n };
    const place = (c: number, r: number) => at(90 - ((r + 0.5) / n) * 180, ((c + 0.5) / n) * 360 - 180);

    it('run in valleys that never climb', () => {
      let before = Infinity;
      for (let r = 24; r < 40; r += 0.9) {
        // The terrain's own shift bends the river, so look for it along the row.
        const across = Array.from({ length: 401 }, (_, i) => {
          const p = place(col + (i - 200) / 333, r);
          return [drawnHeight(p, maps), drawnHeight(p, dry)];
        });
        const bed = Math.min(...across.map(([wet]) => wet)), around = Math.min(...across.map(([, d]) => d));
        expect(bed).toBeLessThan(around + 5);
        expect(bed).toBeLessThan(before + 15);
        before = bed;
      }
    });

    it('leave the land away from them alone', () => {
      for (let r = 24; r < 40; r++) expect(drawnHeight(place(col + 8, r), maps)).toBe(drawnHeight(place(col + 8, r), dry));
    });

    it('have no steps where cells meet', () => {
      for (let r = 24; r < 40; r += 2.37) {
        let last: number | null = null;
        for (let c = col - 0.8; c < col + 0.8; c += 0.0005) {
          const h = drawnHeight(place(c, r), maps);
          if (last !== null) expect(Math.abs(h - last)).toBeLessThan(200);
          last = h;
        }
      }
    });

    it('end in level lakes', () => {
      const a = drawnHeight(place(40.5, 30.45), maps), b = drawnHeight(place(40.55, 30.55), maps);
      expect(Math.abs(a - b)).toBeLessThan(6);
    });
  });
});

describe('ViewMesh', () => {
  const view = new ViewMesh(40, 24, { value: null });
  const heights = map((row, col) => 1500 + 1000 * Math.sin(row) * Math.cos(col * 0.7));
  view.setHeights(heights, SIZE);

  it('puts a vertex exactly under the viewer, so the ground there is the computed ground', () => {
    const p = at(12, 34);
    const ground = view.surfaceRadius(p);
    expect(ground).toBeCloseTo(1 + drawnHeight(p, { heights: heights, size: SIZE }) * DISPLACEMENT_SCALE, 12);
    const eye = new THREE.Vector3(...p).multiplyScalar(ground + 1.8e-6);
    view.update(eye);
    expect((view.uniforms.uNadir.value as THREE.Vector3).distanceTo(new THREE.Vector3(...p))).toBeLessThan(1e-12);
    expect(view.uniforms.uEyeRadius.value).toBeCloseTo(ground + 1.8e-6 - 1, 12);
    expect(view.uniforms.uRings.value.x).toBeLessThan(2e-6); // rings of a few metres at the feet
  });

  it('reaches just past the horizon from any height', () => {
    for (const r of [1.00001, 1.1, 3, 10]) {
      view.update(new THREE.Vector3(0, 0, r));
      const { x: inner, y: growth } = view.uniforms.uRings.value as THREE.Vector3;
      const reach = inner * (Math.exp(growth) - 1);
      expect(reach).toBeGreaterThan(Math.acos(1 / r) + Math.acos(1 / 1.009));
      expect(reach).toBeLessThan(Math.PI);
    }
  });

  it('faces outwards', () => {
    const g = ringGeometry(3, 8);
    const pos = g.getAttribute('position'), index = g.getIndex()!;
    view.update(new THREE.Vector3(0.3, 0.5, 2));
    const { uNadir: n, uEast: e, uNorth: u } = view.uniforms;
    const vertex = (i: number) => {
      const s = Math.sin(pos.getX(i)), c = Math.cos(pos.getX(i));
      return new THREE.Vector3().addScaledVector(n.value, c)
        .addScaledVector(e.value, s * pos.getY(i)).addScaledVector(u.value, s * pos.getZ(i));
    };
    for (let f = 0; f < index.count; f += 3) {
      const [a, b, c] = [0, 1, 2].map((k) => vertex(index.getX(f + k)));
      const normal = b.clone().sub(a).cross(c.clone().sub(a));
      expect(normal.dot(a)).toBeGreaterThan(0);
    }
  });
});
