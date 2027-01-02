// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import * as THREE from 'three';
import { Sky, skyQuality } from '../src/render/sky';
import { ATMOSPHERE_TOP, CLOUD_RADIUS } from '../src/render/shaders/atmosphere';

function setUp() {
  const scene = new THREE.Scene();
  const sky = new Sky(scene, new THREE.Vector3(1, 0, 0), skyQuality('SwiftShader'), {});
  const drawn: unknown[] = [];
  const renderer = {
    getRenderTarget: () => null, setRenderTarget: () => {}, render: (what: unknown) => drawn.push(what),
  } as unknown as THREE.WebGLRenderer;
  return { scene, sky, drawn, renderer };
}

describe('Sky', () => {
  it('draws the cloud pattern once per map', () => {
    const { sky, drawn, renderer } = setUp();
    sky.update(renderer);
    expect(sky.areCloudsShown()).toBe(false); // no map yet
    sky.setCloudCover(new Uint8Array(16).fill(100), 4);
    sky.update(renderer);
    sky.update(renderer);
    expect(sky.areCloudsShown()).toBe(true);
    expect(drawn).toHaveLength(1);
    sky.setCloudCover(new Uint8Array(16).fill(200), 4);
    sky.update(renderer);
    expect(drawn).toHaveLength(2);
  });

  it('hides clouds and their shadows under data, and when switched off', () => {
    const { sky, renderer } = setUp();
    sky.setCloudCover(new Uint8Array(16).fill(100), 4);
    const shown = () => { sky.update(renderer); return [sky.areCloudsShown(), sky.uniforms.uCloudiness.value]; };
    expect(shown()).toEqual([true, 1]);
    sky.setDataShown(true);
    expect(shown()).toEqual([false, 0]);
    sky.setDataShown(false);
    sky.setCloudsVisible(false);
    expect(shown()).toEqual([false, 0]);
    sky.setCloudsVisible(true);
    expect(shown()).toEqual([true, 1]);
  });

  it('keeps clouds above the highest peaks and inside the air', () => {
    expect(CLOUD_RADIUS).toBeGreaterThan(1 + 9000e-6);
    expect(ATMOSPHERE_TOP).toBeGreaterThan(CLOUD_RADIUS);
  });

  it('uses the cheap setting on software renderers only', () => {
    const software = skyQuality('ANGLE (Google, Vulkan 1.3.0 (SwiftShader Device), SwiftShader driver)');
    const gpu = skyQuality('ANGLE (NVIDIA, NVIDIA GeForce RTX 2070 Direct3D11)');
    expect(software.airSteps).toBeLessThan(gpu.airSteps);
  });

  it('removes everything it added', () => {
    const { scene, sky } = setUp();
    sky.dispose();
    expect(scene.children).toHaveLength(0);
  });
});
