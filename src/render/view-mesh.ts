// The mesh the planet is drawn with, and what its shaders need to know about the viewer.

import * as THREE from 'three';
import { ATMOSPHERE_TOP } from './shaders/atmosphere';
import { DETAIL_OCTAVES, detailFrequency, drawnHeight, gridPoint, type TerrainMaps, type Vec3 } from './terrain-detail';

/** Globe radii per metre of height: about 6 times true scale. */
export const DISPLACEMENT_SCALE = 1e-6;
/** Angle from which the highest peaks still show above the horizon. */
const PEAK_ANGLE = Math.acos(1 / 1.011) + 0.02;
const SMALLEST_RING = 1e-6;

/** Rings round the viewer. Positions hold how far out (0 to 1) and the cosine and sine of the bearing. */
export function ringGeometry(rings: number, spokes: number): THREE.BufferGeometry {
  const positions = new Float32Array((rings + 1) * spokes * 3);
  const indices: number[] = [];
  for (let ring = 0; ring <= rings; ring++) {
    for (let spoke = 0; spoke < spokes; spoke++) {
      const bearing = (2 * Math.PI * spoke) / spokes;
      positions.set([ring / rings, Math.cos(bearing), Math.sin(bearing)], (ring * spokes + spoke) * 3);
      if (ring === rings) continue;
      const next = (spoke + 1) % spokes;
      const a = ring * spokes + spoke, b = ring * spokes + next, c = a + spokes, d = b + spokes;
      if (ring > 0) indices.push(a, b, d);
      indices.push(a, d, c);
    }
  }
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute('position', new THREE.BufferAttribute(positions, 3));
  geometry.setIndex(new THREE.BufferAttribute(new Uint32Array(indices), 1));
  // The shader places the vertices, so this is the only true bound.
  geometry.boundingSphere = new THREE.Sphere(new THREE.Vector3(), ATMOSPHERE_TOP);
  return geometry;
}

export class ViewMesh {
  readonly geometry: THREE.BufferGeometry;
  /** Shared by the terrain and every overlay. */
  readonly uniforms: Record<string, THREE.IUniform>;
  private map: TerrainMaps | null = null;

  constructor(private readonly rings: number, spokes: number, heightMap: THREE.IUniform, finest = 0) {
    this.geometry = ringGeometry(rings, spokes);
    this.uniforms = {
      uHeightMap: heightMap,
      uLand: { value: null },
      uWater: { value: null },
      uSeed: { value: 0 },
      uDisplacementScale: { value: DISPLACEMENT_SCALE },
      uNadir: { value: new THREE.Vector3(0, 0, 1) },
      uNadirCell: { value: [0, 0] },
      uNadirPart: { value: new THREE.Vector2() },
      uOctaveCell: { value: new Int32Array(DETAIL_OCTAVES * 3) },
      uOctavePart: { value: new Float32Array(DETAIL_OCTAVES * 3) },
      uEast: { value: new THREE.Vector3(1, 0, 0) },
      uNorth: { value: new THREE.Vector3(0, 1, 0) },
      uEyeRadius: { value: 1 },
      uPixelAngle: { value: 0.001 }, // between neighbouring pixels
      uFinest: { value: finest },
      uRings: { value: new THREE.Vector3(1, 1, 1) },
    };
  }

  setHeights(heights: Float32Array, size: number): void {
    this.map = { ...this.map, heights, size };
  }

  /** What the fine terrain follows; see TerrainMaps. Textures of the same maps go in uLand and uWater. */
  setLand(land: Uint8Array, water: Uint8Array, seed: number): void {
    if (this.map) this.map = { ...this.map, land, water, seed };
    this.uniforms.uSeed.value = seed;
  }

  /** Distance from the globe's centre to the drawn surface in a direction (unit length). */
  surfaceRadius(p: Vec3): number {
    return 1 + (this.map ? Math.max(0, drawnHeight(p, this.map)) : 0) * DISPLACEMENT_SCALE;
  }

  /** Call before each frame: centres the rings under the viewer. */
  update(eye: THREE.Vector3): void {
    const r = eye.length();
    const p: Vec3 = [eye.x / r, eye.y / r, eye.z / r];
    const u = this.uniforms;
    (u.uNadir.value as THREE.Vector3).set(...p);
    u.uEyeRadius.value = r - 1;

    const east = Math.abs(p[1]) < 0.99999
      ? new THREE.Vector3(-p[2], 0, p[0]).normalize() : new THREE.Vector3(1, 0, 0);
    (u.uEast.value as THREE.Vector3).copy(east);
    (u.uNorth.value as THREE.Vector3).crossVectors(east, u.uNadir.value as THREE.Vector3).normalize();

    const size = this.map?.size ?? 1;
    const place = gridPoint(p, size);
    u.uNadirCell.value = place.map(Math.floor);
    (u.uNadirPart.value as THREE.Vector2).set(place[0] - Math.floor(place[0]), place[1] - Math.floor(place[1]));
    for (let i = 0; i < DETAIL_OCTAVES; i++) {
      for (let axis = 0; axis < 3; axis++) {
        const q = p[axis] * detailFrequency(i);
        u.uOctaveCell.value[i * 3 + axis] = Math.floor(q);
        u.uOctavePart.value[i * 3 + axis] = q - Math.floor(q);
      }
    }

    const inner = THREE.MathUtils.clamp(0.5 * (r - this.surfaceRadius(p)), SMALLEST_RING, 2);
    const outer = Math.min(Math.PI, Math.acos(Math.min(1, 1 / r)) + PEAK_ANGLE);
    const growth = Math.log(outer / inner + 1);
    (u.uRings.value as THREE.Vector3).set(inner, growth, growth / this.rings);
  }
}
