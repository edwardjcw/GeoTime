// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import * as THREE from 'three';
import { bundle } from './state-bundle';
import { Sky, skyQuality } from '../src/render/sky';
import { ATMOSPHERE_TOP, CLOUD_RADIUS } from '../src/render/shaders/atmosphere';

function setUp(graphics = 'SwiftShader') {
  const scene = new THREE.Scene();
  const sky = new Sky(scene, new THREE.Vector3(1, 0, 0), skyQuality(graphics), {});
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
    sky.setWeather(bundle(16, { cloudCover: new Uint8Array(16).fill(100) }), 4);
    sky.update(renderer);
    sky.update(renderer);
    expect(sky.areCloudsShown()).toBe(true);
    expect(drawn).toHaveLength(1);
    sky.setWeather(bundle(16, { cloudCover: new Uint8Array(16).fill(200) }), 4);
    sky.update(renderer);
    expect(drawn).toHaveLength(2);
  });

  it('moves clouds with the wind, faster from orbit, and swaps each set only while it is out of sight', () => {
    const { sky, renderer } = setUp('NVIDIA');
    const drift = sky.uniforms.uDrift.value as THREE.Vector3;
    const moved = (height: number) => {
      sky.update(renderer, height, 0);
      const before = drift.x;
      sky.update(renderer, height, 0.1);
      return drift.x - before;
    };
    expect(moved(2)).toBeGreaterThan(10 * moved(0));
    let last = drift.clone();
    for (let now = 0.2; now < 120; now += 0.2) {
      sky.update(renderer, 2, now);
      if (Math.abs(drift.x - last.x) > 0.001) expect(drift.z).toBeGreaterThan(0.99);
      if (Math.abs(drift.y - last.y) > 0.001) expect(drift.z).toBeLessThan(0.01);
      last = drift.clone();
    }
  });

  it('leaves clouds standing on software renderers, which then read them once', () => {
    const { sky, renderer } = setUp();
    for (let now = 0; now < 5; now++) sky.update(renderer, 2, now);
    expect((sky.uniforms.uDrift.value as THREE.Vector3).length()).toBe(0);
  });

  it('hides clouds and their shadows under data, and when switched off', () => {
    const { sky, renderer } = setUp();
    sky.setWeather(bundle(16, { cloudCover: new Uint8Array(16).fill(100) }), 4);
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
