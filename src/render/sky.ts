// Everything above the ground: clouds, air and stars.

import * as THREE from 'three';
import {
  ATMOSPHERE_TOP, CLOUD_RADIUS, skyFragmentShader, skyVertexShader, starFragmentShader, starVertexShader,
} from './shaders/atmosphere';
import {
  cloudBakeFragmentShader, cloudBakeVertexShader, cloudFragmentShader, cloudVertexShader,
} from './shaders/clouds';

/** How finely the scene is drawn. Software renderers, as on CI, get the low setting. */
export interface SkyQuality {
  airSteps: number;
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
const HIGH: SkyQuality = { airSteps: 12, antialias: true, finest: 0, resolution: 1, cloudTexture: 4096, rings: 260, spokes: 360 };
const LOW: SkyQuality = { airSteps: 3, antialias: false, finest: 0.0016, resolution: 0.5, cloudTexture: 1024, rings: 140, spokes: 180 };

export function skyQuality(rendererName: string): SkyQuality {
  return /swiftshader|llvmpipe|software|basic render/i.test(rendererName) ? LOW : HIGH;
}

const STAR_COUNT = 2500;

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
  readonly uniforms: Record<'uSunDirection' | 'uAirSteps' | 'uClouds' | 'uCloudiness', THREE.IUniform>;

  private readonly clouds: THREE.Mesh<THREE.SphereGeometry, THREE.ShaderMaterial>;
  private readonly air: THREE.Mesh<THREE.SphereGeometry, THREE.ShaderMaterial>;
  private readonly stars: THREE.Points<THREE.BufferGeometry, THREE.ShaderMaterial>;

  private cover = new THREE.DataTexture(new Uint8Array([0]), 1, 1, THREE.RedFormat, THREE.UnsignedByteType);
  private readonly cloudTarget: THREE.WebGLRenderTarget;
  private readonly bakeMaterial: THREE.ShaderMaterial;
  private readonly bakeQuad: THREE.Mesh;
  private stale = false;
  private cloudsWanted = true;
  private dataShown = false;

  constructor(private readonly scene: THREE.Scene, sunDirection: THREE.Vector3, quality: SkyQuality,
    viewer: Record<string, THREE.IUniform>) {
    this.cloudTarget = new THREE.WebGLRenderTarget(quality.cloudTexture, quality.cloudTexture / 2, {
      format: THREE.RGBAFormat, type: THREE.UnsignedByteType, depthBuffer: false,
      minFilter: THREE.LinearFilter, magFilter: THREE.LinearFilter, wrapS: THREE.RepeatWrapping,
    });
    this.uniforms = {
      uSunDirection: { value: sunDirection },
      uAirSteps: { value: quality.airSteps },
      uClouds: { value: this.cloudTarget.texture },
      uCloudiness: { value: 0 }, // until there is a map
    };

    this.bakeMaterial = new THREE.ShaderMaterial({
      uniforms: { uCover: { value: this.cover }, uSeed: { value: 1 } },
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

  /** New map of the share of sky under cloud (255 = all of it). */
  setCloudCover(cover: Uint8Array, gridSize: number): void {
    this.cover.dispose();
    this.cover = new THREE.DataTexture(cover, gridSize, gridSize, THREE.RedFormat, THREE.UnsignedByteType);
    this.cover.unpackAlignment = 1;
    this.cover.magFilter = this.cover.minFilter = THREE.LinearFilter;
    this.cover.wrapS = THREE.RepeatWrapping;
    this.cover.flipY = true;
    this.cover.needsUpdate = true;
    this.bakeMaterial.uniforms.uCover.value = this.cover;
    this.stale = true;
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

  /** Call before each frame. */
  update(renderer: THREE.WebGLRenderer): void {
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
    this.cloudTarget.dispose();
  }
}
