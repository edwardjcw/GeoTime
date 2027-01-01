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
    render() {}
    dispose() {}
  }
  return { ...actual, WebGLRenderer };
});

const { GlobeRenderer } = await import('../src/render/globe-renderer');

const GRID = 4;
const heights = (value: number) => new Float32Array(GRID * GRID).fill(value);

function meshes(globe: InstanceType<typeof GlobeRenderer>): THREE.Mesh[] {
  const scene = (globe as unknown as { scene: THREE.Scene }).scene;
  return scene.children.filter((c): c is THREE.Mesh => c instanceof THREE.Mesh);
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

  it('draws the water on the terrain mesh, so sea floor cannot poke through', () => {
    const all = meshes(globe);
    const water = all.find((m) => m.material instanceof THREE.MeshPhongMaterial)!;
    const terrain = all.find((m) => m.material instanceof THREE.ShaderMaterial)!;
    expect(water.geometry).toBe(terrain.geometry);
    const { position, normal } = terrain.geometry.attributes;
    expect(normal.array).toEqual(position.array);
  });

  it('releases every texture, material and geometry on dispose', () => {
    const live = new Set<object>();
    for (const mesh of meshes(globe)) {
      const material = mesh.material as THREE.Material;
      const owned: Array<THREE.EventDispatcher<{ dispose: object }>> = [mesh.geometry, material];
      if (material instanceof THREE.ShaderMaterial) {
        for (const u of Object.values(material.uniforms)) {
          if (u.value instanceof THREE.Texture) owned.push(u.value);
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
});
