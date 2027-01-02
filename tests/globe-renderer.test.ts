// @vitest-environment jsdom
// GlobeRenderer with WebGL stubbed out: checks which resources materials point at
// and that replaced ones are released.

import { beforeEach, describe, it, expect, vi } from 'vitest';
import * as THREE from 'three';

vi.mock('three', async (importActual) => {
  const actual = await importActual<typeof import('three')>();
  class WebGLRenderer {
    domElement = document.createElement('canvas');
    setPixelRatio() {}
    setSize() {}
    getContext() { return { getExtension: () => null }; }
    getRenderTarget() { return null; }
    setRenderTarget() {}
    render() {}
    dispose() {}
  }
  return { ...actual, WebGLRenderer };
});

const { GlobeRenderer } = await import('../src/render/globe-renderer');
const { displacementGlsl } = await import('../src/render/shaders/globe');
const { groundColors } = await import('../src/render/ground-colors');

const GRID = 4;
const heights = (value: number) => new Float32Array(GRID * GRID).fill(value);

function meshes(globe: InstanceType<typeof GlobeRenderer>): THREE.Mesh[] {
  const scene = (globe as unknown as { scene: THREE.Scene }).scene;
  // The sky has its own tests.
  return scene.children.filter((c): c is THREE.Mesh => c instanceof THREE.Mesh
    && 'uHeightMap' in (c.material as THREE.ShaderMaterial).uniforms);
}

describe('GlobeRenderer', () => {
  let globe: InstanceType<typeof GlobeRenderer>;

  beforeEach(() => {
    globe = new GlobeRenderer(document.createElement('div'));
    globe.updateHeightMap(heights(1), GRID);
    globe.updatePlateMap(new Uint16Array(GRID * GRID).fill(1), GRID);
    globe.updateColorMap(new Uint8Array(GRID * GRID * 4), GRID);
    globe.updateEventLayerMap(new Array(GRID * GRID).fill(1), GRID, 'VolcanicAsh');
    globe.setPlateOverlayVisible(true);
    globe.setBiomeOverlayVisible(true);
    globe.setEventLayerVisible(true);
  });

  it('gives terrain and every overlay the new height texture', () => {
    const latest = heights(2);
    globe.updateHeightMap(latest, GRID);
    const textures = meshes(globe)
      .map((m) => m.material)
      .filter((m): m is THREE.ShaderMaterial => m instanceof THREE.ShaderMaterial)
      .map((m) => m.uniforms.uHeightMap.value as THREE.DataTexture);
    expect(textures).toHaveLength(4); // terrain, plates, biome, event layer
    for (const t of textures) expect(t.image.data).toBe(latest);
  });

  it('displaces terrain and overlays alike, with the sea surface at sea level', () => {
    const materials = meshes(globe).map((m) => m.material as THREE.ShaderMaterial);
    for (const m of materials) {
      expect(m.vertexShader).toContain(displacementGlsl);
      expect(m.uniforms.uDisplacementScale.value).toBe(materials[0].uniforms.uDisplacementScale.value);
    }
    expect(displacementGlsl).toMatch(/max\(heightBetweenCells\(\), 0\.0\)/);
    const { position, normal } = meshes(globe)[0].geometry.attributes;
    expect(normal.array).toEqual(position.array);
  });

  it('draws the ground colours and releases the old ones', () => {
    const n = GRID * GRID;
    const ground = {
      heightMap: heights(100),
      temperatureMap: new Float32Array(n).fill(25), precipitationMap: new Float32Array(n).fill(2000),
      biomass: new Uint8Array(n).fill(255), landIce: new Uint8Array(n), rockType: new Uint8Array(n),
      soil: new Uint8Array(n).fill(255), cloudCover: new Uint8Array(n).fill(128), oxygen: 0.2,
    };
    const terrain = meshes(globe)[0].material as THREE.ShaderMaterial;
    const old = terrain.uniforms.uGround.value as THREE.DataTexture;
    const disposed = vi.fn();
    old.addEventListener('dispose', disposed);
    globe.updateGround(ground, GRID);
    expect(disposed).toHaveBeenCalled();
    const { data } = (terrain.uniforms.uGround.value as THREE.DataTexture).image;
    expect([...data!.slice(0, 4)]).toEqual([...groundColors(ground, GRID).slice(0, 4)]);
  });

  it('places the camera above a given point, looking at the globe', () => {
    globe.setCameraView(30, 90, 2);
    const { position } = globe.getCamera();
    expect(position.x).toBeCloseTo(0);
    expect(position.y).toBeCloseTo(1);
    expect(position.z).toBeCloseTo(Math.sqrt(3));
  });

  it('releases every texture, material and geometry on dispose', () => {
    const live = new Set<object>();
    for (const mesh of meshes(globe)) {
      const material = mesh.material as THREE.Material;
      const owned: Array<THREE.EventDispatcher<{ dispose: object }>> = [mesh.geometry, material];
      if (material instanceof THREE.ShaderMaterial) {
        for (const u of Object.values(material.uniforms)) {
          if (u.value instanceof THREE.Texture && !u.value.isRenderTargetTexture) owned.push(u.value);
        }
      }
      for (const o of owned) {
        live.add(o);
        o.addEventListener('dispose', () => live.delete(o));
      }
    }
    expect(live.size).toBeGreaterThan(8);
    globe.dispose();
    expect(live.size).toBe(0);
  });

  it('stands at eye height on the drawn surface in first person, and sees the ground', () => {
    const size = 64;
    const rugged = new Float32Array(size * size).map((_, i) => 4000 * Math.sin(i * 0.37) * Math.cos(Math.floor(i / size) * 0.9));
    globe.updateHeightMap(rugged, size);
    const mesh = meshes(globe)[0];
    const scale = (mesh.material as THREE.ShaderMaterial).uniforms.uDisplacementScale.value as number;

    // The vertex shader, in double precision.
    const sphere = mesh.geometry.getAttribute('position');
    const uv = mesh.geometry.getAttribute('uv');
    const texel = (r: number, c: number) => rugged[Math.min(size - 1, Math.max(0, r)) * size + ((c % size) + size) % size];
    const vertex = (i: number) => {
      const s = uv.getX(i) * size - 0.5, t = (1 - uv.getY(i)) * size - 0.5;
      const c = Math.floor(s), r = Math.floor(t), fs = s - c, ft = t - r;
      const h = (texel(r, c) * (1 - fs) + texel(r, c + 1) * fs) * (1 - ft)
        + (texel(r + 1, c) * (1 - fs) + texel(r + 1, c + 1) * fs) * ft;
      return new THREE.Vector3().fromBufferAttribute(sphere, i).multiplyScalar(1 + Math.max(0, h) * scale);
    };
    const index = mesh.geometry.getIndex()!;
    const drawnRadius = (direction: THREE.Vector3) => {
      const ray = new THREE.Ray(new THREE.Vector3(), direction);
      const hit = new THREE.Vector3();
      for (let f = 0; f < index.count; f += 3) {
        const a = index.getX(f);
        if (new THREE.Vector3().fromBufferAttribute(sphere, a).dot(direction) < 0.99) continue;
        if (ray.intersectTriangle(vertex(a), vertex(index.getX(f + 1)), vertex(index.getX(f + 2)), false, hit)) return hit.length();
      }
      throw new Error('no triangle in that direction');
    };

    for (const [lat, lon] of [[10.3, 20.7], [-47.1, 179.9], [71.9, -101.3], [0.4, 91.2]]) {
      globe.setCameraView(lat, lon, 1.02);
      globe.render(); // enters first person
      globe.render(); // stands on the ground
      expect(globe.isFirstPersonMode()).toBe(true);
      const camera = globe.getCamera();
      const eye = camera.position.length() - drawnRadius(camera.position.clone().normalize());
      expect(eye / scale).toBeCloseTo(1.8288, 0);
      expect(camera.near).toBeLessThan(eye);
      globe.setCameraView(0, 0, 3);
      globe.render();
    }
    expect(globe.getCamera().far).toBe(100);
  });
});
