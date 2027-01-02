// ─── Globe Renderer ─────────────────────────────────────────────────────────
// Three.js WebGL renderer for the GeoTime globe: a mesh centred on the viewer, displaced by height and
// shaded per pixel (see shaders/globe.ts), with data overlays on the same mesh.

import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import type { StateBundle } from '../api/backend-client';
import { groundColors } from './ground-colors';
import { landforms, waters } from './landforms';
import { DISPLACEMENT_SCALE, ViewMesh } from './view-mesh';
import { globeFragmentShader, globeVertexShader } from './shaders/globe';
import { displacementGlsl, gridUvGlsl } from './shaders/terrain';
import { Sky, skyQuality } from './sky';

// ─── Event-layer overlay shaders (Phase D6) ──────────────────────────────────

const eventLayerVertexShader = /* glsl */ `
${displacementGlsl}
void main() {
  gl_Position = placed(0.003);
}
`;

/** Name of the graphics device, needed before the real canvas exists. */
function graphicsName(): string {
  const gl = document.createElement('canvas').getContext?.('webgl2');
  const info = gl?.getExtension('WEBGL_debug_renderer_info');
  const name = gl && info ? String(gl.getParameter(info.UNMASKED_RENDERER_WEBGL)) : '';
  gl?.getExtension('WEBGL_lose_context')?.loseContext(); // browsers allow only a few at a time
  return name;
}

/** Four bytes per cell, for shaders that read whole cells. */
function cellTexture(rgba: Uint8Array, size: number): THREE.DataTexture {
  const texture = new THREE.DataTexture(rgba, size, size, THREE.RGBAFormat, THREE.UnsignedByteType);
  texture.flipY = true;
  texture.needsUpdate = true;
  return texture;
}

const eventLayerFragmentShader = /* glsl */ `
uniform sampler2D uEventMap;
${gridUvGlsl}
uniform vec3 uNadir;
varying vec3 vOffset;
void main() {
  vec4 col = texture2D(uEventMap, gridUv(uNadir + vOffset));
  if (col.a < 0.01) discard;
  gl_FragColor = col;
}
`;

/** RGB colour (0-255) per event type for the heatmap overlay. */
const EVENT_LAYER_PALETTE: Record<string, [number, number, number]> = {
  ImpactEjecta:          [255, 140,  40],
  VolcanicAsh:           [200, 200, 200],
  VolcanicSoot:          [ 80,  80,  80],
  GammaRayBurst:         [ 60, 220, 255],
  OceanAnoxicEvent:      [ 20,  40,  20],
  SnowballGlacial:       [200, 230, 255],
  IronFormation:         [180,  80,  40],
  MeteoriticIron:        [120,  60, 160],
  MassExtinction:        [220,  40,  40],
  CarbonIsotopeExcursion:[40,  200, 100],
  default:               [200, 200,  80],
};

// Each overlay sits a hair above the terrain, at its own height, to prevent z-fighting.
const biomeVertexShader = /* glsl */ `
${displacementGlsl}
void main() {
  gl_Position = placed(0.002);
}
`;

const biomeFragmentShader = /* glsl */ `
uniform sampler2D uBiomeMap;
${gridUvGlsl}
uniform vec3 uNadir;
varying vec3 vOffset;

void main() {
  vec4 col = texture2D(uBiomeMap, gridUv(uNadir + vOffset));
  if (col.a < 0.01) discard;
  gl_FragColor = col;
}
`;

const plateVertexShader = /* glsl */ `
${displacementGlsl}
void main() {
  gl_Position = placed(0.0025);
}
`;

const plateFragmentShader = /* glsl */ `
uniform sampler2D uPlateMap;
uniform sampler2D uSutureMap;
uniform float uMuted;
uniform float uGridSize;
${gridUvGlsl}
uniform vec3 uNadir;
varying vec3 vOffset;

// Hash a float into a pseudo-random colour
vec3 plateColor(float id) {
  float r = fract(sin(id * 127.1) * 43758.5453);
  float g = fract(sin(id * 269.5) * 18347.6412);
  float b = fract(sin(id * 419.2) * 63725.1234);
  return vec3(r, g, b);
}

float plateIdAt(vec2 uv) {
  return texture2D(uPlateMap, uv).r * 65535.0;
}

bool isActiveBoundary(vec2 uv) {
  float id = plateIdAt(uv);
  if (id < 0.5) return false;
  vec2 step = vec2(1.0 / uGridSize, 1.0 / uGridSize);
  float idL = plateIdAt(uv + vec2(-step.x, 0.0));
  float idR = plateIdAt(uv + vec2( step.x, 0.0));
  float idU = plateIdAt(uv + vec2(0.0,  step.y));
  float idD = plateIdAt(uv + vec2(0.0, -step.y));
  return (idL > 0.5 && abs(idL - id) > 0.5)
      || (idR > 0.5 && abs(idR - id) > 0.5)
      || (idU > 0.5 && abs(idU - id) > 0.5)
      || (idD > 0.5 && abs(idD - id) > 0.5);
}

void main() {
  vec2 vUv = gridUv(uNadir + vOffset);
  float id = plateIdAt(vUv);
  if (id < 0.5) discard;
  vec3 col = plateColor(id);
  float alpha = mix(0.35, 0.12, uMuted);

  float suture = texture2D(uSutureMap, vUv).r;
  if (suture > 0.5) {
  // Muted dashed suture (welded terrane boundary)
    float dash = step(0.5, fract((vUv.x + vUv.y) * uGridSize * 0.25));
    col = mix(col, vec3(0.55, 0.45, 0.35), 0.65);
    alpha = mix(0.22, 0.10, uMuted) * dash;
  } else if (isActiveBoundary(vUv)) {
    col = mix(col, vec3(0.85, 0.35, 0.45), 0.55);
    alpha = mix(0.55, 0.28, uMuted);
  }

  gl_FragColor = vec4(col, alpha);
}
`;

// ─── Constants ──────────────────────────────────────────────────────────────

/** How much steeper slopes look to the sun than they are; independent of the scale above. */
const RELIEF_STRENGTH = 12;
/** Towards the sun, which stands still: the camera moves around a fixed globe. */
const EXPOSURE = 1.15;
const SUN_DIRECTION = new THREE.Vector3(5, 3, 5).normalize();
const CAMERA_DISTANCE = 3.0;
// Camera distance at which we enter first-person mode (globe radius = 1.0)
const FIRST_PERSON_THRESHOLD = 1.05;
/** Eye height of someone six feet tall, on the same scale as the terrain (globe radii). */
const EYE_HEIGHT = 1.8288 * DISPLACEMENT_SCALE;
/** First-person view distances (globe radii): from just below the eye to past the highest peaks' horizon. */
const FIRST_PERSON_NEAR = EYE_HEIGHT * 0.25;
const FIRST_PERSON_FAR = 0.5;
const ORBIT_FAR = 100;

// ─── Biome Color Lookup (Whittaker diagram) ──────────────────────────────────

/**
 * Map temperature (°C) × precipitation (mm/yr equivalent) to RGB [0-255].
 * 12-biome Whittaker classification.
 */
function biomeColor(temp: number, precip: number): [number, number, number] {
  if (temp < -15) return [240, 248, 255]; // Ice / polar desert
  if (temp < -5 && precip < 200) return [200, 220, 240]; // Tundra
  if (temp < 5 && precip > 200) return [100, 130, 100];  // Taiga / boreal forest
  if (temp < 10 && precip < 300) return [180, 190, 150]; // Cold desert / steppe
  if (temp < 20 && precip > 600) return [ 60, 120,  50]; // Temperate rainforest
  if (temp < 20 && precip > 300) return [ 80, 150,  60]; // Temperate deciduous
  if (temp < 20 && precip < 300) return [200, 200, 120]; // Temperate grassland / shrubland
  if (temp >= 20 && precip < 200) return [240, 220, 130]; // Hot desert
  if (temp >= 20 && precip < 600) return [170, 200,  80]; // Savanna / dry woodland
  if (temp >= 20 && precip < 1500) return [ 50, 160,  60]; // Subtropical forest
  if (temp >= 20 && precip >= 1500) return [ 10,  80,  10]; // Tropical rainforest
  return [120, 160,  80]; // Default: subtropical
}

// ─── GlobeRenderer Class ────────────────────────────────────────────────────

export class GlobeRenderer {
  private renderer: THREE.WebGLRenderer;
  private scene: THREE.Scene;
  private camera: THREE.PerspectiveCamera;
  private controls: OrbitControls;

  private globeMesh: THREE.Mesh;
  private globeMaterial: THREE.ShaderMaterial;
  private heightTexture: THREE.DataTexture;
  /**
   * Height-map uniform shared by the terrain and every overlay material, so
   * replacing the texture can never leave one of them on a disposed copy.
   */
  private readonly heightUniform: THREE.IUniform<THREE.DataTexture>;

  private plateMesh: THREE.Mesh | null = null;
  private plateMaterial: THREE.ShaderMaterial | null = null;
  private plateTexture: THREE.DataTexture | null = null;
  private sutureTexture: THREE.DataTexture | null = null;
  private plateMuted = false;

  private biomeMesh: THREE.Mesh | null = null;
  private biomeMaterial: THREE.ShaderMaterial | null = null;
  private biomeTexture: THREE.DataTexture | null = null;

  // Event-layer overlay (Phase D6)
  private eventLayerMesh: THREE.Mesh | null = null;
  private eventLayerMaterial: THREE.ShaderMaterial | null = null;
  private eventLayerTexture: THREE.DataTexture | null = null;

  private groundTexture: THREE.DataTexture;
  private waterTexture = cellTexture(new Uint8Array([0, 255, 0, 255]), 1);
  private landTexture = cellTexture(new Uint8Array([128, 0, 0, 255]), 1);
  private readonly sky: Sky;
  private readonly view: ViewMesh;

  private triangleCount: number;
  private _isFirstPerson = false;
  private _cameraChangeCb: ((isFirstPerson: boolean) => void) | null = null;

  // ── First-person controls state ──────────────────────────────────────────
  private _fpKeys = new Set<string>();
  private _fpLat = 0;
  private _fpLon = 0;
  private _fpYaw = 0;
  private _fpPitch = 0;
  /** Height (globe radii) from which the viewer is still coming down, and where that began. */
  private _fpDrop = 0;
  private _fpDropFrom = 0;
  private _fpDropTime = 0;
  private _fpPointerLocked = false;
  private _fpClickHandler: (() => void) | null = null;
  private _fpPLChangeHandler: (() => void) | null = null;
  private _fpMouseHandler: ((e: MouseEvent) => void) | null = null;
  private _fpKeyDownHandler: ((e: KeyboardEvent) => void) | null = null;
  private _fpKeyUpHandler: ((e: KeyboardEvent) => void) | null = null;

  // ── Wind animation overlay ────────────────────────────────────────────────
  private _windCanvas: HTMLCanvasElement | null = null;
  private _windCtx: CanvasRenderingContext2D | null = null;
  private _windU: Float32Array | null = null;
  private _windV: Float32Array | null = null;
  private _windGridSize = 512;
  private _windParticles: Array<{ lat: number; lon: number; age: number; speed: number }> = [];
  private _windAnimActive = false;
  /** Scratch vector to avoid allocations in hot animation path. */
  private _windScratch = new THREE.Vector3();

  constructor(container: HTMLElement) {
    // ── Renderer ──────────────────────────────────────────────────────────
    const quality = skyQuality(graphicsName());
    this.renderer = new THREE.WebGLRenderer({
      antialias: quality.antialias,
      powerPreference: 'high-performance',
      preserveDrawingBuffer: true,
    });
    this.renderer.domElement.dataset.testid = 'globe-canvas';
    this.renderer.setPixelRatio(window.devicePixelRatio * quality.resolution);
    this.renderer.setSize(container.clientWidth, container.clientHeight);
    container.appendChild(this.renderer.domElement);

    // ── Scene ─────────────────────────────────────────────────────────────
    this.scene = new THREE.Scene();
    this.scene.background = new THREE.Color(0x000000);
    // Only the planet's own shader applies this; overlays keep their exact legend colours.
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping;
    this.renderer.toneMappingExposure = EXPOSURE;

    // ── Camera ────────────────────────────────────────────────────────────
    const aspect = container.clientWidth / container.clientHeight;
    // Near plane starts at 0.01 (orbital distance ~3) and is adjusted
    // in render(); standing on the surface needs a much nearer one.
    this.camera = new THREE.PerspectiveCamera(50, aspect, 0.01, ORBIT_FAR);
    this.camera.position.set(0, 0, CAMERA_DISTANCE);

    // ── Controls (arcball with inertia) ───────────────────────────────────
    this.controls = new OrbitControls(this.camera, this.renderer.domElement);
    this.controls.enableDamping = true;
    this.controls.dampingFactor = 0.08;
    this.controls.minDistance = 1.001; // Allow zooming all the way to the surface
    this.controls.maxDistance = 10;

    // ── Height DataTexture (1×1 placeholder, replaced by updateHeightMap) ─
    this.heightTexture = new THREE.DataTexture(
      new Float32Array([0]),
      1,
      1,
      THREE.RedFormat,
      THREE.FloatType,
    );
    this.heightTexture.wrapS = THREE.RepeatWrapping;
    this.heightTexture.flipY = true;
    this.heightTexture.needsUpdate = true;

    this.heightUniform = { value: this.heightTexture };

    // ── Ground colours (1×1 placeholder, replaced by updateGround) ────────
    this.groundTexture = new THREE.DataTexture(
      new Uint8Array([120, 110, 95, 0]),
      1,
      1,
      THREE.RGBAFormat,
      THREE.UnsignedByteType,
    );
    this.groundTexture.needsUpdate = true;

    this.view = new ViewMesh(quality.rings, quality.spokes, this.heightUniform, quality.finest);
    this.view.uniforms.uWater.value = this.waterTexture;
    this.view.uniforms.uLand.value = this.landTexture;
    this.sky = new Sky(this.scene, SUN_DIRECTION, quality, this.view.uniforms);

    // ── Globe ShaderMaterial ──────────────────────────────────────────────
    this.globeMaterial = new THREE.ShaderMaterial({
      uniforms: {
        ...this.view.uniforms,
        ...this.sky.uniforms,
        uReliefStrength: { value: RELIEF_STRENGTH },
        uGround: { value: this.groundTexture },
      },
      vertexShader: globeVertexShader,
      fragmentShader: globeFragmentShader,
    });

    this.triangleCount = this.view.geometry.getIndex()!.count / 3;
    this.globeMesh = new THREE.Mesh(this.view.geometry, this.globeMaterial);
    this.scene.add(this.globeMesh);
  }

  // ── Public API ────────────────────────────────────────────────────────────

  /**
   * Upload a new height map to the GPU for vertex displacement and colouring.
   * @param heightData - Float32 array of elevation values in meters (row-major).
   * @param gridSize   - Width/height of the square grid.
   */
  updateHeightMap(heightData: Float32Array, gridSize: number): void {
    this.heightTexture.dispose();

    this.heightTexture = new THREE.DataTexture(
      heightData,
      gridSize,
      gridSize,
      THREE.RedFormat,
      THREE.FloatType,
    );
    this.heightTexture.magFilter = THREE.LinearFilter;
    this.heightTexture.minFilter = THREE.LinearFilter;
    this.heightTexture.wrapS = THREE.RepeatWrapping;
    this.heightTexture.flipY = true;
    this.heightTexture.needsUpdate = true;

    this.heightUniform.value = this.heightTexture;

    this.view.setHeights(heightData, gridSize); // the viewer stands on it
  }

  /**
   * Upload plate-ID data for an optional translucent overlay.
   * @param plateData - Uint16 plate IDs (row-major).
   * @param gridSize  - Width/height of the square grid.
   */
  updatePlateMap(plateData: Uint16Array, gridSize: number): void {
    // Convert Uint16 → Float32 for texture compatibility
    const floatData = new Float32Array(plateData.length);
    for (let i = 0; i < plateData.length; i++) {
      floatData[i] = plateData[i] / 65535;
    }

    if (this.plateTexture) this.plateTexture.dispose();

    this.plateTexture = new THREE.DataTexture(
      floatData,
      gridSize,
      gridSize,
      THREE.RedFormat,
      THREE.FloatType,
    );
    this.plateTexture.magFilter = THREE.NearestFilter;
    this.plateTexture.minFilter = THREE.NearestFilter;
    this.plateTexture.wrapS = THREE.RepeatWrapping;
    this.plateTexture.flipY = true;
    this.plateTexture.needsUpdate = true;

    if (!this.plateMesh) {
      if (!this.sutureTexture) this.updateSutureMap(new Uint8Array(plateData.length), gridSize);

      this.plateMaterial = new THREE.ShaderMaterial({
        uniforms: {
          uPlateMap: { value: this.plateTexture },
          uSutureMap: { value: this.sutureTexture },
          ...this.view.uniforms,
          uMuted: { value: this.plateMuted ? 1.0 : 0.0 },
          uGridSize: { value: gridSize },
        },
        vertexShader: plateVertexShader,
        fragmentShader: plateFragmentShader,
        transparent: true,
        depthWrite: false,
      });

      // Reuse globe geometry for the overlay (hidden by default)
      this.plateMesh = new THREE.Mesh(
        this.globeMesh.geometry,
        this.plateMaterial,
      );
      this.plateMesh.visible = false;
    } else {
      this.plateMaterial!.uniforms.uPlateMap.value = this.plateTexture;
      this.plateMaterial!.uniforms.uGridSize.value = gridSize;
    }
  }

  /**
   * Upload suture-cell mask for muted/dashed overlay rendering on the plate layer.
   */
  updateSutureMap(sutureData: Uint8Array, gridSize: number): void {
    const floatData = new Float32Array(sutureData.length);
    for (let i = 0; i < sutureData.length; i++) {
      floatData[i] = sutureData[i] > 0 ? 1 : 0;
    }

    if (this.sutureTexture) this.sutureTexture.dispose();

    this.sutureTexture = new THREE.DataTexture(
      floatData,
      gridSize,
      gridSize,
      THREE.RedFormat,
      THREE.FloatType,
    );
    this.sutureTexture.magFilter = THREE.NearestFilter;
    this.sutureTexture.minFilter = THREE.NearestFilter;
    this.sutureTexture.wrapS = THREE.RepeatWrapping;
    this.sutureTexture.flipY = true;
    this.sutureTexture.needsUpdate = true;

    if (this.plateMaterial) {
      this.plateMaterial.uniforms.uSutureMap.value = this.sutureTexture;
    }
  }

  /** Handle window / container resize. */
  resize(width: number, height: number): void {
    this.camera.aspect = width / height;
    this.camera.updateProjectionMatrix();
    this.renderer.setSize(width, height);
    if (this._windCanvas) {
      this._windCanvas.width = width;
      this._windCanvas.height = height;
    }
  }

  /** Render one frame (call inside a rAF loop). */
  render(): void {
    // Skip OrbitControls update when in first-person mode (we drive the camera directly)
    if (!this._isFirstPerson) {
      this.controls.update();
    } else {
      this._applyFirstPersonMovement();
    }

    // Detect first-person mode transition
    const dist = this.camera.position.length();
    const nowFP = dist < FIRST_PERSON_THRESHOLD;
    this._setFirstPerson(nowFP);

    // Dynamically adjust near clipping plane based on camera distance to avoid
    // depth-buffer precision issues at large distances. On the surface it must be nearer than
    // the ground at the viewer's feet, or the ground disappears.
    const near = nowFP ? Math.min(0.01, FIRST_PERSON_NEAR + this._fpDrop * 0.1) : Math.max(0.01, dist * 0.01);
    if (Math.abs(this.camera.near - near) > near * 0.1) {
      this.camera.near = near;
    }
    this.camera.far = nowFP ? FIRST_PERSON_FAR : ORBIT_FAR;
    this.camera.updateProjectionMatrix();

    this.view.update(this.camera.position);
    this.view.uniforms.uPixelAngle.value =
      (2 * Math.tan(THREE.MathUtils.degToRad(this.camera.fov / 2))) / Math.max(1, this.renderer.domElement.height);
    this.sky.setDataShown([this.plateMesh, this.biomeMesh, this.eventLayerMesh].some((m) => m?.visible));
    this.sky.update(this.renderer, this.camera.position.length() - 1, performance.now() / 1000);
    this.renderer.render(this.scene, this.camera);

    // Wind particle animation overlay (runs after WebGL render so particles sit on top)
    if (this._windAnimActive) {
      this._animateWindParticles();
    }
  }

  private _setFirstPerson(active: boolean): void {
    if (active === this._isFirstPerson) return;
    this._isFirstPerson = active;
    this.camera.fov = active ? 75 : 50; // wider at ground level
    if (active) this.enableFirstPersonControls();
    else this.disableFirstPersonControls();
    this._cameraChangeCb?.(active);
  }

  /** Returns true when wind particle animation is running. */
  isWindAnimationActive(): boolean {
    return this._windAnimActive;
  }

  /** Current triangle count of the globe mesh. */
  getTriangleCount(): number {
    return this.triangleCount;
  }

  /** Returns true when the camera is close enough for first-person perspective. */
  isFirstPersonMode(): boolean {
    return this._isFirstPerson;
  }

  /** Returns the current camera distance from the globe centre. */
  getCameraDistance(): number {
    return this.camera.position.length();
  }

  /** Look at the globe's centre from above a point, in degrees; distance is in globe radii. */
  setCameraView(lat: number, lon: number, distance: number): void {
    this._setFirstPerson(false); // render() goes back to it when the new view is close enough
    const latR = THREE.MathUtils.degToRad(THREE.MathUtils.clamp(lat, -89, 89));
    const lonR = THREE.MathUtils.degToRad(lon);
    const r = THREE.MathUtils.clamp(distance, this.controls.minDistance, this.controls.maxDistance);
    this.camera.position.set(
      r * Math.cos(latR) * Math.cos(lonR),
      r * Math.sin(latR),
      r * Math.cos(latR) * Math.sin(lonR),
    );
    this.camera.lookAt(0, 0, 0);
  }

  /** Returns the Three.js perspective camera for external projection use (e.g. label renderer). */
  getCamera(): THREE.PerspectiveCamera {
    return this.camera;
  }

  /** WebGL canvas used for rendering and orbit-control input. */
  getDomElement(): HTMLCanvasElement {
    return this.renderer.domElement;
  }

  /** Enable or disable orbit (drag-to-rotate) controls. */
  setOrbitControlsEnabled(enabled: boolean): void {
    if (!this._isFirstPerson) {
      this.controls.enabled = enabled;
    }
  }

  /**
   * Return the WebGL renderer name reported by the browser for the front-end GPU.
   * Uses the WEBGL_debug_renderer_info extension when available; falls back to a generic label.
   */
  getWebGLRendererInfo(): string {
    const gl = this.renderer.getContext();
    const ext = gl.getExtension('WEBGL_debug_renderer_info');
    if (ext) {
      return gl.getParameter(ext.UNMASKED_RENDERER_WEBGL) as string;
    }
    return 'WebGL (info unavailable)';
  }

  /** Register a callback for first-person mode transitions. */
  onCameraChange(cb: (isFirstPerson: boolean) => void): void {
    this._cameraChangeCb = cb;
  }

  /**
   * Upload pre-computed RGBA colour data as the colour overlay texture.
   * This is the low-level method; all per-layer overlays funnel through here.
   * @param rgba      - Uint8Array of RGBA bytes (row-major, same grid).
   * @param gridSize  - Width/height of the square grid.
   */
  updateColorMap(rgba: Uint8Array, gridSize: number): void {
    if (this.biomeTexture) this.biomeTexture.dispose();

    this.biomeTexture = new THREE.DataTexture(
      rgba,
      gridSize,
      gridSize,
      THREE.RGBAFormat,
      THREE.UnsignedByteType,
    );
    this.biomeTexture.magFilter = THREE.LinearFilter;
    this.biomeTexture.minFilter = THREE.LinearFilter;
    this.biomeTexture.wrapS = THREE.RepeatWrapping;
    this.biomeTexture.flipY = true;
    this.biomeTexture.needsUpdate = true;

    if (!this.biomeMesh) {
      this.biomeMaterial = new THREE.ShaderMaterial({
        uniforms: {
          uBiomeMap: { value: this.biomeTexture },
          ...this.view.uniforms,
        },
        vertexShader: biomeVertexShader,
        fragmentShader: biomeFragmentShader,
        transparent: true,
        depthWrite: false,
      });

      this.biomeMesh = new THREE.Mesh(
        this.globeMesh.geometry,
        this.biomeMaterial,
      );
      this.biomeMesh.visible = false;
    } else {
      this.biomeMaterial!.uniforms.uBiomeMap.value = this.biomeTexture;
    }
  }

  /**
   * Build and upload a biome overlay texture from temperature and precipitation maps.
   * Uses the Whittaker biome classification (temperature × precipitation).
   * @param temperatureMap  - Float32 array of °C values (row-major, same grid).
   * @param precipitationMap - Float32 array of mm/yr equivalent values.
   * @param gridSize         - Width/height of the square grid.
   */
  updateClimateMap(
    temperatureMap: Float32Array,
    precipitationMap: Float32Array,
    gridSize: number,
  ): void {
    const cellCount = gridSize * gridSize;
    const rgba = new Uint8Array(cellCount * 4);

    for (let i = 0; i < cellCount; i++) {
      const [r, g, b] = biomeColor(temperatureMap[i], precipitationMap[i]);
      rgba[i * 4 + 0] = r;
      rgba[i * 4 + 1] = g;
      rgba[i * 4 + 2] = b;
      rgba[i * 4 + 3] = 180;
    }

    this.updateColorMap(rgba, gridSize);
  }

  /**
   * Colour the ground of the plain terrain view from climate, rock, soil, plants and ice, draw its
   * rivers and lakes, and spread clouds over it.
   * @param gridSize - Width/height of the square grid.
   */
  updateGround(state: StateBundle, gridSize: number): void {
    this.groundTexture.dispose();
    this.groundTexture = new THREE.DataTexture(
      groundColors(state, gridSize), gridSize, gridSize, THREE.RGBAFormat, THREE.UnsignedByteType);
    this.groundTexture.magFilter = THREE.LinearFilter;
    this.groundTexture.minFilter = THREE.LinearFilter;
    this.groundTexture.wrapS = THREE.RepeatWrapping;
    this.groundTexture.flipY = true;
    this.groundTexture.needsUpdate = true;
    this.globeMaterial.uniforms.uGround.value = this.groundTexture;
    const land = landforms(state), water = waters(state);
    this.waterTexture.dispose();
    this.landTexture.dispose();
    this.view.uniforms.uWater.value = this.waterTexture = cellTexture(water, gridSize);
    this.view.uniforms.uLand.value = this.landTexture = cellTexture(land, gridSize);
    this.view.setLand(land, water, state.pattern);
    this.sky.setWeather(state, gridSize);
  }

  /** Switch clouds on or off. They also step aside while a data overlay is showing. */
  setCloudsVisible(visible: boolean): void {
    this.sky.setCloudsVisible(visible);
  }

  /** Show or hide the plate overlay. */
  setPlateOverlayVisible(visible: boolean): void {
    if (this.plateMesh) {
      this.plateMesh.visible = visible;
      if (visible) {
        this._ensureOverlayInScene(this.plateMesh);
        this.plateMesh.renderOrder = 2;
      }
    }
  }

  /** Dim plate overlay before plate-tectonics onset (proto-lithosphere era). */
  setPlateOverlayMuted(muted: boolean): void {
    this.plateMuted = muted;
    if (this.plateMaterial) {
      this.plateMaterial.uniforms.uMuted.value = muted ? 1.0 : 0.0;
    }
  }

  /** Show or hide the biome/climate overlay. */
  setBiomeOverlayVisible(visible: boolean): void {
    if (this.biomeMesh) {
      this.biomeMesh.visible = visible;
      if (visible) {
        this._ensureOverlayInScene(this.biomeMesh);
        this.biomeMesh.renderOrder = 1;
      }
    }
  }

  /** Add an overlay mesh to the scene and move it to the top of the draw list. */
  private _ensureOverlayInScene(mesh: THREE.Mesh): void {
    if (mesh.parent) {
      mesh.parent.remove(mesh);
    }
    this.scene.add(mesh);
  }

  /**
   * Upload a scalar float[] event-layer thickness map and render it as a
   * heatmap overlay on the globe.  Call `setEventLayerVisible(true)` to show it.
   * @param values     - One thickness value per grid cell (row-major).
   * @param gridSize   - Width/height of the square grid.
   * @param eventType  - EventType name used to pick the colour palette.
   */
  updateEventLayerMap(values: ArrayLike<number>, gridSize: number, eventType: string): void {
    const cellCount = gridSize * gridSize;
    const rgba = new Uint8Array(cellCount * 4);

    // Find max thickness for normalisation
    let maxVal = 0;
    for (let i = 0; i < cellCount; i++) {
      if (values[i] > maxVal) maxVal = values[i];
    }
    if (maxVal === 0) maxVal = 1;

    // Pick colour palette by event type
    const palette = EVENT_LAYER_PALETTE[eventType] ?? EVENT_LAYER_PALETTE['default'];

    for (let i = 0; i < cellCount; i++) {
      const t = Math.min(1, values[i] / maxVal);
      if (t < 0.001) {
        rgba[i * 4 + 3] = 0; // transparent where no layer
        continue;
      }
      rgba[i * 4 + 0] = Math.round(palette[0] * t);
      rgba[i * 4 + 1] = Math.round(palette[1] * t);
      rgba[i * 4 + 2] = Math.round(palette[2] * t);
      rgba[i * 4 + 3] = Math.round(180 * t);
    }

    if (this.eventLayerTexture) this.eventLayerTexture.dispose();
    this.eventLayerTexture = new THREE.DataTexture(rgba, gridSize, gridSize, THREE.RGBAFormat, THREE.UnsignedByteType);
    this.eventLayerTexture.magFilter = THREE.LinearFilter;
    this.eventLayerTexture.minFilter = THREE.LinearFilter;
    this.eventLayerTexture.wrapS = THREE.RepeatWrapping;
    this.eventLayerTexture.flipY = true;
    this.eventLayerTexture.needsUpdate = true;

    if (!this.eventLayerMesh) {
      this.eventLayerMaterial = new THREE.ShaderMaterial({
        uniforms: {
          uEventMap:          { value: this.eventLayerTexture },
          ...this.view.uniforms,
        },
        vertexShader: eventLayerVertexShader,
        fragmentShader: eventLayerFragmentShader,
        transparent: true,
        depthWrite: false,
      });
      this.eventLayerMesh = new THREE.Mesh(this.globeMesh.geometry, this.eventLayerMaterial);
      this.eventLayerMesh.visible = false;
    } else {
      this.eventLayerMaterial!.uniforms.uEventMap.value = this.eventLayerTexture;
    }
  }

  /** Show or hide the event-layer overlay. */
  setEventLayerVisible(visible: boolean): void {
    if (this.eventLayerMesh) {
      this.eventLayerMesh.visible = visible;
      if (visible) {
        this._ensureOverlayInScene(this.eventLayerMesh);
        this.eventLayerMesh.renderOrder = 3;
      }
    }
  }

  /**
   * Raycast from screen coordinates to the globe surface and return lat/lon.
   * @param x - Screen X coordinate relative to container.
   * @param y - Screen Y coordinate relative to container.
   * @param containerWidth  - Container pixel width.
   * @param containerHeight - Container pixel height.
   * @returns { lat, lon } in degrees or null if the ray misses the globe.
   */
  screenToLatLon(
    x: number,
    y: number,
    containerWidth: number,
    containerHeight: number,
  ): { lat: number; lon: number } | null {
    const ndc = new THREE.Vector2(
      (x / containerWidth) * 2 - 1,
      -(y / containerHeight) * 2 + 1,
    );
    const raycaster = new THREE.Raycaster();
    raycaster.setFromCamera(ndc, this.camera);
    const point = raycaster.ray.intersectSphere(new THREE.Sphere(undefined, 1), new THREE.Vector3());
    if (!point) return null;

    const r = point.length();
    const lat = Math.asin(Math.max(-1, Math.min(1, point.y / r))) * (180 / Math.PI);
    const lon = Math.atan2(point.z, point.x) * (180 / Math.PI);
    return { lat, lon };
  }

  /** Release all GPU resources. */
  dispose(): void {
    this.disableFirstPersonControls();
    this.controls.dispose();

    this.heightTexture.dispose();
    this.globeMaterial.dispose();
    this.globeMesh.geometry.dispose();
    this.scene.remove(this.globeMesh);

    // Overlays share the globe geometry, disposed above.
    this.plateTexture?.dispose();
    this.sutureTexture?.dispose();
    this.plateMaterial?.dispose();
    this.biomeTexture?.dispose();
    this.biomeMaterial?.dispose();
    this.eventLayerTexture?.dispose();
    this.eventLayerMaterial?.dispose();
    this.groundTexture.dispose();
    this.waterTexture.dispose();
    this.landTexture.dispose();
    this.sky.dispose();
    this.scene.clear();

    if (this._windCanvas) {
      this._windCanvas.remove();
      this._windCanvas = null;
      this._windCtx = null;
    }

    this.renderer.dispose();
    this.renderer.domElement.remove();
  }

  // ── First-person controls ─────────────────────────────────────────────────

  private enableFirstPersonControls(): void {
    const canvas = this.renderer.domElement;

    // Derive lat/lon from current camera position
    const pos = this.camera.position;
    const r = pos.length();
    this._fpLat = Math.asin(Math.max(-1, Math.min(1, pos.y / r))) * (180 / Math.PI);
    this._fpLon = Math.atan2(pos.z, pos.x) * (180 / Math.PI);
    this._fpYaw = 0;
    this._fpPitch = 0;
    this._fpDrop = this._fpDropFrom = Math.max(0, r - 1);
    this._fpDropTime = performance.now();

    this.controls.enabled = false;

    this._fpClickHandler = () => {
      if (!this._fpPointerLocked) canvas.requestPointerLock();
    };
    canvas.addEventListener('click', this._fpClickHandler);

    this._fpPLChangeHandler = () => {
      this._fpPointerLocked = document.pointerLockElement === canvas;
    };
    document.addEventListener('pointerlockchange', this._fpPLChangeHandler);

    this._fpMouseHandler = (e: MouseEvent) => {
      if (this._fpPointerLocked) {
        this._fpYaw += e.movementX * 0.15;
        this._fpPitch = Math.max(-80, Math.min(80, this._fpPitch - e.movementY * 0.15));
      }
    };
    document.addEventListener('mousemove', this._fpMouseHandler);

    this._fpKeyDownHandler = (e: KeyboardEvent) => { this._fpKeys.add(e.code); };
    this._fpKeyUpHandler = (e: KeyboardEvent) => { this._fpKeys.delete(e.code); };
    document.addEventListener('keydown', this._fpKeyDownHandler);
    document.addEventListener('keyup', this._fpKeyUpHandler);
  }

  private disableFirstPersonControls(): void {
    const canvas = this.renderer.domElement;

    this.controls.enabled = true;
    this._fpPointerLocked = false;
    this._fpKeys.clear();

    if (this._fpClickHandler) {
      canvas.removeEventListener('click', this._fpClickHandler);
      this._fpClickHandler = null;
    }
    if (this._fpPLChangeHandler) {
      document.removeEventListener('pointerlockchange', this._fpPLChangeHandler);
      this._fpPLChangeHandler = null;
    }
    if (this._fpMouseHandler) {
      document.removeEventListener('mousemove', this._fpMouseHandler);
      this._fpMouseHandler = null;
    }
    if (this._fpKeyDownHandler) {
      document.removeEventListener('keydown', this._fpKeyDownHandler);
      this._fpKeyDownHandler = null;
    }
    if (this._fpKeyUpHandler) {
      document.removeEventListener('keyup', this._fpKeyUpHandler);
      this._fpKeyUpHandler = null;
    }

    if (document.pointerLockElement === canvas) document.exitPointerLock();

    // Reset camera orientation to look at globe center
    this.camera.up.set(0, 1, 0);
    this.camera.lookAt(0, 0, 0);
    this.controls.target.set(0, 0, 0);
  }

  private _applyFirstPersonMovement(): void {
    // Press Escape to exit first-person mode by pulling camera back
    if (this._fpKeys.has('Escape')) {
      const dir = this.camera.position.clone().normalize();
      this.camera.position.copy(dir.multiplyScalar(1.5));
      this._fpKeys.clear();
      return;
    }

    const SPEED_DEG = 0.05; // movement speed in degrees per frame
    const yawRad = this._fpYaw * (Math.PI / 180);
    const latRad = this._fpLat * (Math.PI / 180);
    const cosLat = Math.max(Math.abs(Math.cos(latRad)), 0.01);

    let dlat = 0;
    let dlonNorm = 0;

    if (this._fpKeys.has('KeyW') || this._fpKeys.has('ArrowUp')) {
      dlat += Math.cos(yawRad); dlonNorm += Math.sin(yawRad);
    }
    if (this._fpKeys.has('KeyS') || this._fpKeys.has('ArrowDown')) {
      dlat -= Math.cos(yawRad); dlonNorm -= Math.sin(yawRad);
    }
    if (this._fpKeys.has('KeyA') || this._fpKeys.has('ArrowLeft')) {
      dlat += Math.sin(yawRad); dlonNorm -= Math.cos(yawRad);
    }
    if (this._fpKeys.has('KeyD') || this._fpKeys.has('ArrowRight')) {
      dlat -= Math.sin(yawRad); dlonNorm += Math.cos(yawRad);
    }

    if (dlat !== 0 || dlonNorm !== 0) {
      this._fpLat = Math.max(-89, Math.min(89, this._fpLat + dlat * SPEED_DEG));
      this._fpLon += (dlonNorm * SPEED_DEG) / cosLat;
      this._fpLon = ((this._fpLon + 180) % 360 + 360) % 360 - 180;
    }

    // Stand on the surface as it is drawn, with the sea at sea level.
    const latR = this._fpLat * (Math.PI / 180);
    const lonR = this._fpLon * (Math.PI / 180);
    const camR = this.view.surfaceRadius(
      [Math.cos(latR) * Math.cos(lonR), Math.sin(latR), Math.cos(latR) * Math.sin(lonR)]) + EYE_HEIGHT + this._fpDrop;
    const cx = camR * Math.cos(latR) * Math.cos(lonR);
    const cy = camR * Math.sin(latR);
    const cz = camR * Math.cos(latR) * Math.sin(lonR);
    this.camera.position.set(cx, cy, cz);

    // Surface coordinate frame
    const up = new THREE.Vector3(cx, cy, cz).normalize();
    const north = new THREE.Vector3(
      -Math.sin(latR) * Math.cos(lonR),
      Math.cos(latR),
      -Math.sin(latR) * Math.sin(lonR),
    );
    const east = new THREE.Vector3(-Math.sin(lonR), 0, Math.cos(lonR));

    // Come down smoothly, lifting the gaze from the ground below to the horizon.
    const left = this._fpDrop > 0 ? Math.log(1 + this._fpDrop / EYE_HEIGHT) / Math.log(1 + this._fpDropFrom / EYE_HEIGHT) : 0;
    const now = performance.now();
    const seconds = THREE.MathUtils.clamp((now - this._fpDropTime) / 1000, 1 / 60, 0.25); // about 1.5 s in all
    this._fpDropTime = now;
    this._fpDrop = this._fpDrop > EYE_HEIGHT ? this._fpDrop * Math.exp(-7.5 * seconds) : 0;

    // Compute look direction from yaw (horizontal) and pitch (vertical)
    const pitchR = THREE.MathUtils.lerp(this._fpPitch, -85, left) * (Math.PI / 180);
    const lookDir = new THREE.Vector3()
      .addScaledVector(north, Math.cos(pitchR) * Math.cos(yawRad))
      .addScaledVector(east, Math.cos(pitchR) * Math.sin(yawRad))
      .addScaledVector(up, Math.sin(pitchR));

    this.camera.up.copy(up);
    this.camera.lookAt(cx + lookDir.x, cy + lookDir.y, cz + lookDir.z);
  }

  // ── Wind animation ────────────────────────────────────────────────────────

  /**
   * Start animated wind-particle overlay using pre-fetched wind vectors.
   * Particles trace wind streamlines across the globe surface.
   * @param windU  - Zonal wind component per cell (westward-positive, m/s-equivalent).
   * @param windV  - Meridional wind component per cell (northward-positive).
   * @param gridSize - Width/height of the square grid.
   */
  startWindAnimation(windU: number[], windV: number[], gridSize: number): void {
    this._windU = new Float32Array(windU);
    this._windV = new Float32Array(windV);
    this._windGridSize = gridSize;

    // Lazy-create the canvas overlay
    if (!this._windCanvas) {
      const domEl = this.renderer.domElement;
      const container = domEl.parentElement;
      if (!container) return;
      this._windCanvas = document.createElement('canvas');
      this._windCanvas.style.cssText = 'position:absolute;top:0;left:0;pointer-events:none;';
      this._windCanvas.width = domEl.clientWidth || domEl.width;
      this._windCanvas.height = domEl.clientHeight || domEl.height;
      // Insert after the WebGL canvas so it sits on top
      container.insertBefore(this._windCanvas, domEl.nextSibling);
      this._windCtx = this._windCanvas.getContext('2d');
    }

    // Spawn particles spread across the globe
    const PARTICLE_COUNT = 2500;
    this._windParticles = Array.from({ length: PARTICLE_COUNT }, () => ({
      lat: Math.random() * 178 - 89,
      lon: Math.random() * 360 - 180,
      age: Math.random(),
      speed: 0.7 + Math.random() * 0.6,
    }));

    this._windAnimActive = true;
  }

  /** Stop and hide the wind animation overlay. */
  stopWindAnimation(): void {
    this._windAnimActive = false;
    this._windParticles = [];
    if (this._windCanvas && this._windCtx) {
      this._windCtx.clearRect(0, 0, this._windCanvas.width, this._windCanvas.height);
    }
  }

  /** Sample the wind vector (U eastward, V northward) at a lat/lon position. */
  private _sampleWindAt(lat: number, lon: number): { u: number; v: number } {
    if (!this._windU || !this._windV) return { u: 0, v: 0 };
    const gs = this._windGridSize;
    const col = Math.round(((lon + 180) / 360) * gs) % gs;
    const row = Math.max(0, Math.min(gs - 1, Math.round(((90 - lat) / 180) * gs)));
    const idx = row * gs + col;
    // Backend windU = westward-positive; we want eastward-positive for standard convention
    return { u: -this._windU[idx], v: this._windV[idx] };
  }

  /**
   * Per-frame wind particle update.  Called at the end of render().
   * Each particle traces the wind field; speed is artificially amplified for
   * visual effect.  Particles that age out are respawned at random positions.
   */
  private _animateWindParticles(): void {
    if (!this._windCtx || !this._windCanvas) return;

    const ctx = this._windCtx;
    const W = this._windCanvas.width;
    const H = this._windCanvas.height;

    // Soft fade of previous frame trails: use destination-out so existing pixels
    // lose alpha rather than accumulating opaque black.  This keeps the WebGL
    // terrain visible through the wind canvas at all times.
    ctx.globalCompositeOperation = 'destination-out';
    ctx.fillStyle = 'rgba(0,0,0,0.06)';
    ctx.fillRect(0, 0, W, H);
    ctx.globalCompositeOperation = 'source-over';

    // Visual amplification: a wind of 10 units should cross ~30° in ~6s (at 60fps)
    // 30° / (6s × 60fps) = 0.083°/frame → SCALE = 0.083 / 10 ≈ 0.008
    const SCALE = 0.01;
    const DEG2RAD = Math.PI / 180;

    const camPos = this.camera.position;

    for (const p of this._windParticles) {
      const { u, v } = this._sampleWindAt(p.lat, p.lon);
      const windSpeed = Math.sqrt(u * u + v * v);

      const prevLat = p.lat;
      const prevLon = p.lon;

      // Move particle along wind vector (account for cosLat compression on longitude)
      const cosLat = Math.max(0.02, Math.cos(p.lat * DEG2RAD));
      p.lat = Math.max(-89, Math.min(89, p.lat + v * SCALE * p.speed));
      p.lon += (u / cosLat) * SCALE * p.speed;
      p.lon = ((p.lon + 180) % 360 + 360) % 360 - 180;
      p.age += 0.004 + 0.003 * Math.min(1, windSpeed / 15);

      if (p.age > 1) {
        p.lat = Math.random() * 178 - 89;
        p.lon = Math.random() * 360 - 180;
        p.age = 0;
        continue;
      }

      // Project prevLat/prevLon to screen
      const latR1 = prevLat * DEG2RAD;
      const lonR1 = prevLon * DEG2RAD;
      this._windScratch.set(
        Math.cos(latR1) * Math.cos(lonR1),
        Math.sin(latR1),
        Math.cos(latR1) * Math.sin(lonR1),
      );
      // Skip particles beyond the horizon: a point p on the unit sphere is in view
      // only when p·camera > 1.
      if (this._windScratch.dot(camPos) < 1) continue;

      this._windScratch.project(this.camera);
      if (this._windScratch.z > 1) continue; // behind clip plane
      const x1 = (this._windScratch.x + 1) * 0.5 * W;
      const y1 = (1 - this._windScratch.y) * 0.5 * H;

      // Project current position
      const latR2 = p.lat * DEG2RAD;
      const lonR2 = p.lon * DEG2RAD;
      this._windScratch.set(
        Math.cos(latR2) * Math.cos(lonR2),
        Math.sin(latR2),
        Math.cos(latR2) * Math.sin(lonR2),
      );
      this._windScratch.project(this.camera);
      if (this._windScratch.z > 1) continue;
      const x2 = (this._windScratch.x + 1) * 0.5 * W;
      const y2 = (1 - this._windScratch.y) * 0.5 * H;

      // Skip segments that are too long (pole distortion / globe-edge artifacts)
      const dx = x2 - x1;
      const dy = y2 - y1;
      if (dx * dx + dy * dy > 80 * 80) continue;

      // Color by wind speed: dark blue (calm) → cyan → white (strong)
      const speedFrac = Math.min(1, windSpeed / 20);
      const cr = Math.round(20 + speedFrac * 235);
      const cg = Math.round(150 + speedFrac * 105);
      const cb = Math.round(255);
      const opacity = (1 - p.age) * Math.min(0.95, 0.3 + speedFrac * 0.6);

      ctx.beginPath();
      ctx.moveTo(x1, y1);
      ctx.lineTo(x2, y2);
      ctx.strokeStyle = `rgba(${cr},${cg},${cb},${opacity.toFixed(2)})`;
      ctx.lineWidth = 1 + speedFrac * 0.8;
      ctx.stroke();
    }
  }
}

