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
    for (const p of places) expect(Math.abs(drawnHeight(p, coast, SIZE))).toBeLessThan(2500);
    const plain = map(() => 5), sea = map(() => -5);
    for (const p of places) {
      expect(drawnHeight(p, plain, SIZE)).toBeGreaterThan(0);
      expect(drawnHeight(p, sea, SIZE)).toBeCloseTo(-5);
    }
  });

  it('roughens mountains more than plains', () => {
    expect(detailHeight(2000, 0, 800, 1)).toBeGreaterThan(10 * detailHeight(2000, 0, 0, 1));
  });

  it('has no seam at the date line or jump at any scale', () => {
    const hills = map((row, col) => 1000 + 500 * Math.sin(row * 0.5) * Math.cos((2 * Math.PI * col) / SIZE * 3));
    for (let lat = -60; lat <= 60; lat += 7) {
      const west = drawnHeight(at(lat, 179.9999999), hills, SIZE), east = drawnHeight(at(lat, -179.9999999), hills, SIZE);
      expect(Math.abs(west - east)).toBeLessThan(0.5);
    }
  });
});

describe('ViewMesh', () => {
  const view = new ViewMesh(40, 24, { value: null });
  const heights = map((row, col) => 1500 + 1000 * Math.sin(row) * Math.cos(col * 0.7));
  view.setHeights(heights, SIZE);

  it('puts a vertex exactly under the viewer, so the ground there is the computed ground', () => {
    const p = at(12, 34);
    const ground = view.surfaceRadius(p);
    expect(ground).toBeCloseTo(1 + drawnHeight(p, heights, SIZE) * DISPLACEMENT_SCALE, 12);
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
