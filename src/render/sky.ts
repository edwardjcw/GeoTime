// Everything above the ground: clouds, air and stars.

import * as THREE from 'three';
import {
  ATMOSPHERE_TOP, CLOUD_RADIUS, skyFragmentShader, skyVertexShader, starFragmentShader, starVertexShader,
} from './shaders/atmosphere';
import {
  cloudBakeFragmentShader, cloudBakeVertexShader, cloudFragmentShader, cloudVertexShader,
} from './shaders/clouds';
import type { StateBundle } from '../api/backend-client';
import { airOf, cloudKinds, STORM_COUNT, storms, windBytes } from './weather';

/** How finely the scene is drawn. Software renderers, as on CI, get the low setting. */
export interface SkyQuality {
  airSteps: number;
  /** Let clouds ride the wind, which takes two sets of them. */
  drift: boolean;
  /** Smooth the edges of shapes with extra samples. */
  antialias: boolean;
  /** Smallest detail drawn on the ground and in clouds (globe radii). */
  finest: number;
  /** Canvas pixels per screen pixel, along each side. */
  resolution: number;
  cloudTexture: number;
  /** Size of the mesh: rings round the viewer, and points on each. */
  rings: number;
  spokes: number;
}
const HIGH: SkyQuality = { airSteps: 12, drift: true, antialias: true, finest: 0, resolution: 1, cloudTexture: 4096, rings: 260, spokes: 360 };
const LOW: SkyQuality = { airSteps: 3, drift: false, antialias: false, finest: 0.0016, resolution: 0.5, cloudTexture: 1024, rings: 140, spokes: 180 };

export function skyQuality(rendererName: string): SkyQuality {
  return /swiftshader|llvmpipe|software|basic render/i.test(rendererName) ? LOW : HIGH;
}

/**
 * Time that one set of clouds rides the wind, in seconds of wind over the globe's radius in metres: wind of
 * 8 m/s carries them some 350 km in it.
 */
const DRIFT_SPAN = 0.007;
/** Seconds that this takes on screen, from orbit and on the ground, where the sky would otherwise race. */
const DRIFT_SECONDS_ORBIT = 60, DRIFT_SECONDS_GROUND = 900;

const STAR_COUNT = 2500;

/** One map of the grid, for smooth lookups. */
function mapTexture(rgba: Uint8Array, size: number): THREE.DataTexture {
  const texture = new THREE.DataTexture(rgba, size, size, THREE.RGBAFormat, THREE.UnsignedByteType);
  texture.magFilter = texture.minFilter = THREE.LinearFilter;
  texture.wrapS = THREE.RepeatWrapping;
  texture.flipY = true;
  texture.needsUpdate = true;
  return texture;
}

/** Stars spread evenly over the sky, most of them faint. Always the same ones. */
function starGeometry(): THREE.BufferGeometry {
  let seed = 20231;
  const random = () => {
    seed = (Math.imul(seed, 1103515245) + 12345) & 0x7fffffff;
    return seed / 0x7fffffff;
  };
  const positions = new Float32Array(STAR_COUNT * 3);
  const brightness = new Float32Array(STAR_COUNT);
  for (let i = 0; i < STAR_COUNT; i++) {
    const y = 2 * random() - 1;
    const angle = 2 * Math.PI * random();
    const r = Math.sqrt(1 - y * y);
    positions.set([r * Math.cos(angle), y, r * Math.sin(angle)], i * 3);
    brightness[i] = random() ** 6;
  }
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute('position', new THREE.BufferAttribute(positions, 3));
  geometry.setAttribute('brightness', new THREE.BufferAttribute(brightness, 1));
  return geometry;
}

export class Sky {
  /** Uniforms that the planet's surface shares, so its shadows and haze match the sky. */
  readonly uniforms: Record<'uSunDirection' | 'uAirSteps' | 'uClouds' | 'uCloudiness' | 'uWind' | 'uDrift'
    | 'uGasDepth' | 'uAbsorbed' | 'uSkylight' | 'uSunlight' | 'uSeaIron', THREE.IUniform>;

  private readonly clouds: THREE.Mesh<THREE.SphereGeometry, THREE.ShaderMaterial>;
  private readonly air: THREE.Mesh<THREE.SphereGeometry, THREE.ShaderMaterial>;
  private readonly stars: THREE.Points<THREE.BufferGeometry, THREE.ShaderMaterial>;

  private cover = mapTexture(new Uint8Array(4), 1);
  private wind = mapTexture(new Uint8Array([128, 128, 0, 255]), 1);
  /** Share of a cycle that the clouds have drifted, and when that was. */
  private drift = 0.25;
  private driftedAt: number | null = null;
  private readonly still: boolean;
  private readonly cloudTarget: THREE.WebGLRenderTarget;
  private readonly bakeMaterial: THREE.ShaderMaterial;
  private readonly bakeQuad: THREE.Mesh;
  private stale = false;
  private cloudsWanted = true;
  private dataShown = false;

  constructor(private readonly scene: THREE.Scene, sunDirection: THREE.Vector3, quality: SkyQuality,
    viewer: Record<string, THREE.IUniform>) {
    this.still = !quality.drift || (globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false);
    this.cloudTarget = new THREE.WebGLRenderTarget(quality.cloudTexture, quality.cloudTexture / 2, {
      format: THREE.RGBAFormat, type: THREE.UnsignedByteType, depthBuffer: false,
      minFilter: THREE.LinearFilter, magFilter: THREE.LinearFilter, wrapS: THREE.RepeatWrapping,
    });
    this.uniforms = {
      uSunDirection: { value: sunDirection },
      uAirSteps: { value: quality.airSteps },
      uClouds: { value: this.cloudTarget.texture },
      uCloudiness: { value: 0 }, // until there is a map
      uWind: { value: this.wind },
      uDrift: { value: new THREE.Vector3() },
      uGasDepth: { value: new THREE.Vector3() },
      uAbsorbed: { value: new THREE.Vector3() },
      uSkylight: { value: new THREE.Vector3() },
      uSunlight: { value: 1 },
      uSeaIron: { value: 0 },
    };
    this.setAir(0.21, 280e-6, 0.7e-6, 0);
    if (!this.still) this.advanceClouds(0);

    this.bakeMaterial = new THREE.ShaderMaterial({
      uniforms: { uCover: { value: this.cover }, uSeed: { value: 1 },
        uStorms: { value: Array.from({ length: STORM_COUNT }, () => new THREE.Vector4()) } },
      vertexShader: cloudBakeVertexShader, fragmentShader: cloudBakeFragmentShader,
      depthTest: false, depthWrite: false,
    });
    this.bakeQuad = new THREE.Mesh(new THREE.PlaneGeometry(2, 2), this.bakeMaterial);
    this.bakeQuad.frustumCulled = false;

    this.stars = new THREE.Points(starGeometry(), new THREE.ShaderMaterial({
      vertexShader: starVertexShader, fragmentShader: starFragmentShader, transparent: true, depthWrite: false,
    }));
    this.stars.frustumCulled = false;
    this.stars.renderOrder = -1;

    // Data overlays take 1 to 3: the air only shows beside the globe, and clouds hide under data.
    this.air = new THREE.Mesh(new THREE.SphereGeometry(ATMOSPHERE_TOP, 128, 64), new THREE.ShaderMaterial({
      uniforms: this.uniforms, vertexShader: skyVertexShader, fragmentShader: skyFragmentShader,
      side: THREE.BackSide, transparent: true, depthWrite: false,
    }));
    this.air.renderOrder = 4;
    this.clouds = new THREE.Mesh(new THREE.SphereGeometry(CLOUD_RADIUS, 256, 128), new THREE.ShaderMaterial({
      uniforms: { ...viewer, ...this.uniforms }, vertexShader: cloudVertexShader, fragmentShader: cloudFragmentShader,
      side: THREE.DoubleSide, transparent: true, depthWrite: false,
    }));
    this.clouds.renderOrder = 5;
    this.clouds.visible = false;
    scene.add(this.stars, this.air, this.clouds);
  }

  /** Clouds, wind and air of a new state. */
  setWeather(state: StateBundle, gridSize: number): void {
    this.cover.dispose();
    this.wind.dispose();
    const { uCover, uStorms, uSeed } = this.bakeMaterial.uniforms;
    uCover.value = this.cover = mapTexture(cloudKinds(state), gridSize);
    this.uniforms.uWind.value = this.wind = mapTexture(windBytes(state), gridSize);
    storms(state, gridSize).forEach((storm, i) => (uStorms.value as THREE.Vector4[])[i].set(...storm));
    uSeed.value = 1 + (state.pattern % 97);
    this.setAir(state.oxygen, state.carbonDioxide, state.methane, state.timeMa);
    this.stale = true;
  }

  private setAir(oxygen: number, carbonDioxide: number, methane: number, timeMa: number): void {
    const air = airOf(oxygen, carbonDioxide, methane, timeMa), u = this.uniforms;
    (u.uGasDepth.value as THREE.Vector3).set(...air.gas);
    (u.uAbsorbed.value as THREE.Vector3).set(...air.absorbed);
    (u.uSkylight.value as THREE.Vector3).set(...air.skylight);
    u.uSunlight.value = air.sun;
    u.uSeaIron.value = air.seaIron;
  }

  /** The user's switch. */
  setCloudsVisible(visible: boolean): void {
    this.cloudsWanted = visible;
  }

  /** Clouds step aside while a data overlay is showing. */
  setDataShown(shown: boolean): void {
    this.dataShown = shown;
  }

  areCloudsShown(): boolean {
    return this.clouds.visible;
  }

  /** Move the clouds on by a share of a drift cycle. */
  private advanceClouds(share: number): void {
    this.drift = (this.drift + share) % 1;
    const second = (this.drift + 0.5) % 1;
    (this.uniforms.uDrift.value as THREE.Vector3).set(
      (this.drift - 0.5) * DRIFT_SPAN, (second - 0.5) * DRIFT_SPAN, // each set is out of sight when it starts over
      0.5 + 0.5 * Math.cos(2 * Math.PI * this.drift));
  }

  /** Call before each frame, with the viewer's height (globe radii) and the time (s). */
  update(renderer: THREE.WebGLRenderer, height = 2, now = 0): void {
    if (this.driftedAt !== null && !this.still) {
      const pace = THREE.MathUtils.clamp(height / 0.5, 0, 1);
      const seconds = Math.min(Math.max(now - this.driftedAt, 0), 0.25); // no leap after a pause
      this.advanceClouds(seconds / (DRIFT_SECONDS_GROUND + (DRIFT_SECONDS_ORBIT - DRIFT_SECONDS_GROUND) * pace));
    }
    this.driftedAt = now;
    const ready = this.cover.image.width > 1;
    this.clouds.visible = ready && this.cloudsWanted && !this.dataShown;
    this.uniforms.uCloudiness.value = this.clouds.visible ? 1 : 0;
    if (!this.stale || !this.clouds.visible) return;
    this.stale = false;
    const before = renderer.getRenderTarget();
    renderer.setRenderTarget(this.cloudTarget);
    renderer.render(this.bakeQuad, new THREE.Camera());
    renderer.setRenderTarget(before);
  }

  dispose(): void {
    for (const part of [this.stars, this.air, this.clouds, this.bakeQuad]) {
      part.geometry.dispose();
      (part.material as THREE.Material).dispose();
      this.scene.remove(part);
    }
    this.cover.dispose();
    this.wind.dispose();
    this.cloudTarget.dispose();
  }
}
