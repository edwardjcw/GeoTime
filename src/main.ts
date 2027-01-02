// ─── GeoTime — Main Entry Point ─────────────────────────────────────────────
// The frontend now delegates all simulation/calculation work to the C# .NET
// backend via REST API calls. The frontend only handles display (Three.js
// rendering, UI shell, cross-section Canvas 2D rendering).

import './style.css';
import { GRID_SIZE } from './shared/types';
import { GlobeRenderer } from './render/globe-renderer';
import { LabelRenderer } from './render/label-renderer';
import {
  renderCrossSection,
  exportCrossSectionPNG,
  getRockName,
  getSoilName,
} from './render/cross-section-renderer';
import { AppShell } from './ui/app-shell';
import * as api from './api/backend-client';
import { LatestRequest, StateReplacementQueue, withRetry } from './async-utils';
import {
  INSPECT_REFRESH_INTERVAL_MS,
  SIM_MIN_POLL_MS,
  computeAdvanceDeltaMa,
  computeSimPollDelayMs,
  shouldAutoRefreshInspectCell,
} from './sim-loop';
import {
  biomassColor,
  biomatterColor,
  buildScalarLayerRgba,
  buildTopoLayerRgba,
  cloudColor,
  computeMapStats,
  organicCarbonColor,
  precipitationColor,
  soilOrderColor,
  temperatureColor,
  type MapStats,
} from './layer-color-mapping';
import { plateLayerLegendTitle } from './plate-tectonics-labels';
import type { CrossSectionProfile as SharedCrossSectionProfile, LatLon } from './shared/types';

// ── Bootstrap ───────────────────────────────────────────────────────────────

const appEl = document.getElementById('app');
if (!appEl) {
  throw new Error('Root element #app not found in the document.');
}

const shell = new AppShell(appEl);
const viewportEl = shell.getViewportElement();
const renderer = new GlobeRenderer(viewportEl);
const labelRenderer = new LabelRenderer(shell.getLabelLayer());

// ── Simulation state (display-only buffers populated from backend) ──────────

/** Current simulation time (Ma), updated from backend. */
let simTimeMa = -4500;
/** Plate-tectonics onset (Ma); lateral motion begins at/after this time. */
let plateTectonicsOnsetMa = -3800;
/** Whether the simulation is paused locally. Change it with setSimPaused(). */
let paused = false;
/** Seed of the planet on display; null until one has been loaded. */
let displayedSeed: number | null = null;
/** Simulation rate (Ma per second of real time). Default matches the slider default (0.010 Ma/s). */
let simRate = 0.01;

// Initialise the HUD time display immediately so it never shows "--"
shell.setSimTime(simTimeMa);
shell.setPlateTectonicsRegime(plateTectonicsOnsetMa, simTimeMa);
shell.setTimelineCursor(0);

// ── Planet generation via backend ───────────────────────────────────────────

function randomSeed(): number {
  return (Math.random() * 0xffff_fffe + 1) >>> 0;
}

function applyPlateTectonicsRegime(onsetMa: number, currentTimeMa: number): void {
  plateTectonicsOnsetMa = onsetMa;
  shell.setPlateTectonicsRegime(onsetMa, currentTimeMa);
  renderer.setPlateOverlayMuted(currentTimeMa < onsetMa);
}

function setSimTimeFromBackend(timeMa: number): void {
  simTimeMa = timeMa;
  shell.setSimTime(timeMa);
  renderer.setPlateOverlayMuted(timeMa < plateTectonicsOnsetMa);
}

// ── Error reporting ─────────────────────────────────────────────────────────
// Leaving or reloading the page cancels every request in flight. Those failures
// say nothing about the app, so they are not reported.

let pageUnloading = false;
window.addEventListener('beforeunload', () => {
  pageUnloading = true;
  // The navigation may still be cancelled, in which case the page lives on.
  setTimeout(() => { pageUnloading = false; }, 5000);
});
window.addEventListener('pagehide', () => { pageUnloading = true; });
window.addEventListener('pageshow', () => { pageUnloading = false; });

function reportError(message: string, err: unknown): void {
  if (pageUnloading) return;
  if (err instanceof Error && err.name === 'AbortError') return;
  console.error(message, err);
}

// ── Replacing and refreshing the backend state ──────────────────────────────

/**
 * New planet, reconnect and restore all swap the whole backend state. They run
 * one at a time, after any tick in flight has finished, and the sim loop stays
 * idle until the last one is done.
 */
const stateQueue = new StateReplacementQueue(
  async () => { await inFlightTick; },
  () => restartSimClock(),
);

const inspectRequests = new LatestRequest();
const labelRequests = new LatestRequest();
/** Shared by all mutually exclusive layers, since they replace each other. */
const layerRequests = new LatestRequest();
const eventLayerRequests = new LatestRequest();
const crossSectionRequests = new LatestRequest();

/** Fetch feature labels; `replaced` drops the old ones even if the fetch fails. */
async function refreshLabels(replaced = false): Promise<void> {
  const isLatest = labelRequests.begin();
  try {
    const labels = await api.fetchFeatureLabels();
    if (isLatest()) labelRenderer.setLabels(labels);
  } catch {
    if (replaced && isLatest()) labelRenderer.setLabels([]); // labels are non-critical
  }
}

/** Show a state bundle as terrain. */
function showStateBundle(bundle: api.StateBundle): void {
  lastStateBundle = bundle;
  renderer.updateHeightMap(bundle.heightMap, GRID_SIZE);
  // Overlays are translucent and can be switched off at any time, so keep this current under them.
  renderer.updateGround(bundle, GRID_SIZE);
}

async function showPlateMaps(isCurrent: () => boolean, signal?: AbortSignal): Promise<void> {
  const [plateMap, sutureMap] = await Promise.all([
    api.getPlateMap(signal),
    api.getSutureMap(signal),
  ]);
  if (!isCurrent()) return;
  renderer.updatePlateMap(plateMap, GRID_SIZE);
  renderer.updateSutureMap(sutureMap, GRID_SIZE);
}

/** Redraw whichever data overlay is showing from current backend state. */
async function refreshActiveOverlay(isCurrent: () => boolean, signal?: AbortSignal): Promise<void> {
  const layer = [...activeDataLayers].pop();
  if (layer === undefined) return;
  const isLatest = layerRequests.observe();
  const paint = await fetchLayerPaint(layer, signal);
  if (isCurrent() && isLatest()) paint();
}

/**
 * Reload everything on screen after the backend state was replaced: terrain,
 * plates, overlays, labels, inspector, cross-section and time.
 */
async function refreshDisplay(
  state: { seed: number; timeMa: number; plateTectonicsOnsetMa?: number },
  isCurrent: () => boolean,
): Promise<void> {
  const bundle = await api.getStateBundle(GRID_SIZE * GRID_SIZE);
  if (!isCurrent()) return;

  showStateBundle(bundle);
  displayedSeed = state.seed;
  shell.setSeed(state.seed);
  shell.setTriangleCount(renderer.getTriangleCount());
  if (state.plateTectonicsOnsetMa !== undefined) {
    applyPlateTectonicsRegime(state.plateTectonicsOnsetMa, state.timeMa);
  }
  setSimTimeFromBackend(state.timeMa);
  shell.setTimelineCursor(4500 + state.timeMa);

  // Encode seed in URL fragment for sharing
  window.location.hash = `seed=${state.seed}`;

  if (inspectPanelVisible) refreshInspectCell({ force: true });
  void refreshLabels(true);
  void refreshEventLayerTypes();
  void refreshEventLayer();
  if (shell.isCrossSectionOpen()) void refreshCrossSection();

  api.listSnapshots().then((info) => {
    shell.setLoadStateEnabled(info.count > 0);
  }).catch(() => {/* ignore */});

  // Fetch and display the compute backend indicator (GPU vs CPU)
  api.getComputeInfo().then((info) => {
    shell.setComputeMode(info.isGpu, info.deviceName, info.memoryMb ?? 0, renderer.getWebGLRendererInfo());
  }).catch(() => {/* backend may not be ready yet – ignore */});

  await Promise.all([showPlateMaps(isCurrent), refreshActiveOverlay(isCurrent)]);
}

function doGeneratePlanet(seed: number): Promise<void> {
  return stateQueue.run(async (isCurrent) => {
    try {
      const onsetGa = shell.getPlateTectonicsOnsetGa();
      const result = await api.generatePlanet(seed, onsetGa);
      if (!isCurrent()) return;
      totalTickCount = 0;

      // The old planet's cross-section means nothing on the new one.
      closeCrossSection();

      await refreshDisplay({ plateTectonicsOnsetMa: -onsetGa * 1000, ...result }, isCurrent);

      api.reportClientPerf('client_planet_generate', {
        seed: result.seed,
        plateCount: result.plateCount,
        hotspotCount: result.hotspotCount,
        timeMa: result.timeMa,
        triangleCount: renderer.getTriangleCount(),
      });
    } catch (err) {
      reportError('Failed to generate planet:', err);
    }
  });
}

// Parse seed from URL fragment if available
function seedFromURL(): number | null {
  const hash = window.location.hash;
  const match = hash.match(/seed=(\d+)/);
  if (match) {
    const val = Number(match[1]);
    if (val > 0 && val <= 0xffff_fffe) return val;
  }
  return null;
}

/** Starting camera from `#view=lat,lon,distance` (degrees; globe radius = 1), if given. */
function applyViewFromURL(): void {
  const match = window.location.hash.match(/view=(-?[\d.]+),(-?[\d.]+),([\d.]+)/);
  if (match) renderer.setCameraView(Number(match[1]), Number(match[2]), Number(match[3]));
}

/** Waits between attempts to reach the backend at startup (ms). */
const STARTUP_RETRY_DELAYS_MS = [500, 1000, 2000];

/**
 * Show the planet the backend already has, or generate one if it has none. When
 * the backend cannot be reached nothing is generated, since that could replace a
 * running planet; the hub's onConnected handler tries again later.
 */
async function loadPlanet(): Promise<void> {
  let generate = false;
  await stateQueue.run(async (isCurrent) => {
    try {
      const status = await withRetry(api.getPlanetStatus, STARTUP_RETRY_DELAYS_MS);
      if (status.exists) {
        await withRetry(() => refreshDisplay(status, isCurrent), STARTUP_RETRY_DELAYS_MS);
      } else {
        generate = isCurrent();
      }
    } catch (err) {
      reportError('Failed to load the planet from the backend:', err);
    }
  });
  if (generate) await doGeneratePlanet(seedFromURL() ?? randomSeed());
}

async function startSession(): Promise<void> {
  await loadPlanet();
  try {
    const info = await api.getDiagnosticsSession();
    console.info(`[GeoTime] Performance session log: ${info.logPath}`);
    api.reportClientPerf('client_session_start', {
      userAgent: navigator.userAgent,
      viewport: { width: window.innerWidth, height: window.innerHeight },
      devicePixelRatio: window.devicePixelRatio,
      logPath: info.logPath,
    });
  } catch {
    /* diagnostics optional at startup */
  }
}

// ── Cross-Section Draw Mode ─────────────────────────────────────────────────

let drawModeActive = false;
let drawPoints: LatLon[] = [];
let lastCrossSectionProfile: api.CrossSectionProfile | null = null;
/** Path of the cross-section on display, for refreshing it. */
let crossSectionPath: LatLon[] = [];

/** Sync draw-mode UI and disable globe rotation while placing cross-section points. */
function syncDrawModeUi(): void {
  shell.setDrawMode(drawModeActive, drawPoints.length);
  renderer.setOrbitControlsEnabled(!drawModeActive);
  renderer.getDomElement().style.cursor = drawModeActive ? 'crosshair' : '';
}

// Cross-section zoom level (1 = 100%, range 0.5 – 4×)
let crossSectionZoom = 1;

/** Render a cross-section profile into the panel canvas at the current zoom level. */
function renderCrossSectionToPanel(profile: api.CrossSectionProfile, showLabels: boolean): void {
  const canvas = shell.getCrossSectionCanvas();
  const scrollEl = shell.getCrossSectionScrollEl();
  const panelW = scrollEl.clientWidth || 960;
  const w = Math.max(200, Math.round(panelW * crossSectionZoom));
  const h = Math.max(100, Math.round(280 * crossSectionZoom));
  // The API and shared types have compatible shapes; cast via unknown for safety
  renderCrossSection(profile as unknown as SharedCrossSectionProfile, {
    width: w,
    height: h,
    showLabels,
    showLegend: true,
  }, canvas);
}

/** Fetch the cross-section along `crossSectionPath` and show it. */
async function refreshCrossSection(): Promise<void> {
  if (crossSectionPath.length < 2) return;
  const isLatest = crossSectionRequests.begin();
  try {
    const profile = await api.getCrossSection(crossSectionPath);
    if (!isLatest()) return;
    lastCrossSectionProfile = profile;
    shell.showCrossSection();
    renderCrossSectionToPanel(profile, shell.areLabelsVisible());
  } catch (err) {
    if (isLatest()) reportError('Cross-section request failed:', err);
  }
}

/** Forget the cross-section, including one being drawn or still loading. */
function closeCrossSection(): void {
  crossSectionRequests.invalidate();
  shell.hideCrossSection();
  lastCrossSectionProfile = null;
  crossSectionPath = [];
  drawModeActive = false;
  drawPoints = [];
  crossSectionZoom = 1;
  syncDrawModeUi();
}

shell.onDrawMode(() => {
  drawModeActive = !drawModeActive;
  if (drawModeActive) {
    drawPoints = [];
  }
  syncDrawModeUi();
});

shell.onLabelToggle((visible) => {
  // Re-render if a profile is active
  if (lastCrossSectionProfile) {
    renderCrossSectionToPanel(lastCrossSectionProfile, visible);
  }
});

shell.onExportPng(() => {
  const canvas = shell.getCrossSectionCanvas();
  const dataUrl = exportCrossSectionPNG(canvas);
  const link = document.createElement('a');
  link.download = 'cross-section.png';
  link.href = dataUrl;
  link.click();
});

shell.onCloseCrossSection(closeCrossSection);

shell.onCrossSectionZoomIn(() => {
  crossSectionZoom = Math.min(4, crossSectionZoom + 0.5);
  if (lastCrossSectionProfile) {
    renderCrossSectionToPanel(lastCrossSectionProfile, shell.areLabelsVisible());
  }
});

shell.onCrossSectionZoomOut(() => {
  crossSectionZoom = Math.max(0.5, crossSectionZoom - 0.5);
  if (lastCrossSectionProfile) {
    renderCrossSectionToPanel(lastCrossSectionProfile, shell.areLabelsVisible());
  }
});

shell.onCrossSectionZoomReset(() => {
  crossSectionZoom = 1;
  if (lastCrossSectionProfile) {
    renderCrossSectionToPanel(lastCrossSectionProfile, shell.areLabelsVisible());
  }
});

// ── Layer overlay toggle handling ────────────────────────────────────────────

// Track which non-plate data overlay layers are currently active
const activeDataLayers = new Set<string>();

/** Latest height/temperature/precipitation bundle from the most recent sim advance. */
let lastStateBundle: api.StateBundle | null = null;

function logLayerMapStats(layer: string, stats: MapStats): void {
  console.debug(
    `[layer:${layer}] min=${stats.min.toFixed(3)} max=${stats.max.toFixed(3)} ` +
    `mean=${stats.mean.toFixed(3)} stddev=${stats.stddev.toFixed(3)}`,
  );
}

/** Return the cached map if there is one, else fetch it. */
async function loadLayerMap(
  layer: string,
  cached: Float32Array | Uint8Array | undefined,
  fetchMap: (signal?: AbortSignal) => Promise<Float32Array | Uint8Array>,
  signal?: AbortSignal,
): Promise<Float32Array> {
  const loaded = cached ?? await fetchMap(signal);
  const data = loaded instanceof Float32Array ? loaded : Float32Array.from(loaded);
  logLayerMapStats(layer, computeMapStats(data));
  return data;
}

// ── Layer legend definitions ──────────────────────────────────────────────────

const LAYER_LEGENDS: Record<string, { title: string; items: Array<{ color: string; label: string }> }> = {
  temperature: {
    title: 'Temperature',
    items: [
      { color: 'rgb(0,0,200)',     label: '<= -40 \u00b0C (polar)' },
      { color: 'rgb(100,100,220)', label: '-20 \u00b0C (cold)' },
      { color: 'rgb(255,255,255)', label: '0 °C (freezing)' },
      { color: 'rgb(230,120,120)', label: '+20 °C (warm)' },
      { color: 'rgb(255,0,0)',     label: '+45 °C (hot)' },
    ],
  },
  precipitation: {
    title: 'Precipitation',
    items: [
      { color: 'rgb(200,160,60)',   label: '0 mm/yr (arid)' },
      { color: 'rgb(120,190,140)',  label: '600 mm/yr' },
      { color: 'rgb(40,180,180)',   label: '1500 mm/yr' },
      { color: 'rgb(20,220,240)',   label: '2500+ mm/yr (wet)' },
    ],
  },
  clouds: {
    title: 'Cloud Cover',
    items: [
      { color: 'rgb(60,60,60)',   label: 'Clear' },
      { color: 'rgb(150,150,150)', label: 'Partly cloudy' },
      { color: 'rgb(255,255,255)', label: 'Overcast' },
    ],
  },
  biomass: {
    title: 'Biomass',
    items: [
      { color: 'rgb(10,40,10)',   label: '0 kg/m² (barren)' },
      { color: 'rgb(15,120,15)',  label: '4 kg/m²' },
      { color: 'rgb(20,190,20)',  label: '8 kg/m²' },
      { color: 'rgb(30,230,30)',  label: '12+ kg/m² (lush)' },
    ],
  },
  biomatter: {
    title: 'Biomatter Density',
    items: [
      { color: 'rgb(28,18,80)',    label: '0 kg C/m² (sparse)' },
      { color: 'rgb(59,52,130)',   label: '1 kg C/m²' },
      { color: 'rgb(89,86,180)',   label: '2 kg C/m²' },
      { color: 'rgb(120,120,230)', label: '3+ kg C/m² (dense)' },
    ],
  },
  'organic-carbon': {
    title: 'Organic Carbon',
    items: [
      { color: 'rgb(45,30,12)',   label: '0 kg C/m² (lean)' },
      { color: 'rgb(99,68,27)',   label: '2 kg C/m²' },
      { color: 'rgb(153,106,42)', label: '4 kg C/m²' },
      { color: 'rgb(180,125,50)', label: '5+ kg C/m² (rich)' },
    ],
  },
  topo: {
    title: 'Topography',
    items: [
      { color: 'rgb(0,20,140)',   label: 'Deep ocean' },
      { color: 'rgb(20,100,180)', label: 'Shallow ocean' },
      { color: 'rgb(100,200,240)', label: 'Coastal / shelf' },
      { color: 'rgb(50,210,70)',  label: 'Lowland' },
      { color: 'rgb(210,190,50)', label: 'Highland' },
      { color: 'rgb(190,110,35)', label: 'Mountains' },
      { color: 'rgb(255,255,255)', label: 'Peaks / ice' },
    ],
  },
  biome: {
    title: 'Biome (Whittaker)',
    items: [
      { color: 'rgb(240,248,255)', label: 'Ice / polar desert' },
      { color: 'rgb(200,220,240)', label: 'Tundra' },
      { color: 'rgb(100,130,100)', label: 'Boreal forest' },
      { color: 'rgb(60,120,50)',   label: 'Temperate rainforest' },
      { color: 'rgb(80,150,60)',   label: 'Temperate deciduous' },
      { color: 'rgb(200,200,120)', label: 'Grassland / shrubland' },
      { color: 'rgb(240,220,130)', label: 'Hot desert' },
      { color: 'rgb(170,200,80)',  label: 'Savanna' },
      { color: 'rgb(10,80,10)',    label: 'Tropical rainforest' },
    ],
  },
  soil: {
    title: 'Soil Orders (USDA)',
    items: [
      { color: 'rgb(160,120,60)',  label: 'Alfisols (moist forest)' },
      { color: 'rgb(100,80,40)',   label: 'Andisols (volcanic)' },
      { color: 'rgb(230,200,120)', label: 'Aridisols (desert)' },
      { color: 'rgb(200,180,140)', label: 'Entisols (young/thin)' },
      { color: 'rgb(220,240,255)', label: 'Gelisols (permafrost)' },
      { color: 'rgb(60,100,60)',   label: 'Histosols (organic/bog)' },
      { color: 'rgb(140,170,100)', label: 'Inceptisols (weakly dev.)' },
      { color: 'rgb(180,140,80)',  label: 'Mollisols (grassland)' },
      { color: 'rgb(80,50,20)',    label: 'Oxisols (tropical)' },
      { color: 'rgb(100,130,160)', label: 'Spodosols (boreal)' },
      { color: 'rgb(120,80,40)',   label: 'Ultisols (humid subtrop.)' },
      { color: 'rgb(160,100,140)', label: 'Vertisols (clay-rich)' },
    ],
  },
  plates: {
    title: 'Tectonic Plates',
    items: [
      { color: 'rgba(128,200,100,0.5)', label: 'Plate (random colour)' },
      { color: 'rgba(217,89,115,0.55)', label: 'Active plate boundary' },
      { color: 'rgba(140,115,90,0.22)', label: 'Suture (welded terrane)' },
    ],
  },
  weather: {
    title: 'Weather Patterns',
    items: [
      { color: 'rgb(255,130,10)',  label: 'ITCZ (tropical convergence)' },
      { color: 'rgb(40,130,230)',  label: 'Polar front' },
      { color: 'rgb(255,240,120)', label: 'Subtropical high (dry air)' },
      { color: 'rgb(130,140,165)', label: 'Orographic front' },
      { color: 'rgba(255,80,50,0.9)',  label: '🌀 Tropical cyclone' },
      { color: 'rgba(80,160,255,0.9)', label: '🌀 Extratropical cyclone' },
      { color: 'rgb(40,200,255)',  label: '💨 Wind particles (toggle)' },
    ],
  },
};

// ── Weather state ─────────────────────────────────────────────────────────────
let weatherMonth = 0;         // currently displayed month (0 = January)
let weatherLayerPausedSim = false;
let lastWeatherResult: api.WeatherPatternResult | null = null; // cached for wind toggle

/** Build an RGBA texture from weather pattern data — meteorological map style.
 *
 * The texture is mostly transparent so the terrain shows through as a base.
 * Atmospheric features are rendered as semi-transparent colored overlays:
 *   - ITCZ: warm orange glow near the equatorial convergence zone
 *   - Polar front: cool blue tint at 50-70° latitude
 *   - Subtropical high: faint pale-yellow haze at 22-38° (dry, sinking air)
 *   - Orographic front: grey shadow on steep mountain slopes
 *   - Cyclones: circular gradient blooms (red for tropical, blue for extratropical)
 *
 * Jet-stream animation is handled separately by the wind-particle canvas overlay,
 * so it is intentionally omitted from the static texture.
 */
function renderWeatherPattern(result: api.WeatherPatternResult): Uint8Array {
  const cellCount = GRID_SIZE * GRID_SIZE;
  const rgba = new Uint8Array(cellCount * 4); // all zeros = transparent

  for (let i = 0; i < cellCount; i++) {
    const front = result.frontType[i] ?? 0;
    const intensity = result.frontIntensity[i] ?? 0;
    if (intensity < 0.05 || front === 0) continue;

    let r = 0, g = 0, b = 0, a = 0;

    switch (front) {
      case 1: // ITCZ — warm orange/amber convergence zone
        r = 255; g = 130; b = 10;
        a = Math.round(intensity * 170);
        break;
      case 2: // Polar front — cold blue band
        r = 40; g = 130; b = 230;
        a = Math.round(intensity * 160);
        break;
      case 3: // Subtropical high — very faint pale-yellow (dry descending air)
        r = 255; g = 240; b = 120;
        a = Math.round(intensity * 55);
        break;
      case 4: // Orographic front — grey mountain shadow
        r = 130; g = 140; b = 165;
        a = Math.round(intensity * 130);
        break;
    }

    rgba[i * 4 + 0] = r;
    rgba[i * 4 + 1] = g;
    rgba[i * 4 + 2] = b;
    rgba[i * 4 + 3] = a;
  }

  // Overlay cyclone positions as radial gradient "blooms"
  const gs = GRID_SIZE;
  for (const cyc of result.cyclonePositions ?? []) {
    const col = Math.round(((cyc.lon + 180) / 360) * gs);
    const row = Math.round(((90 - cyc.lat) / 180) * gs);
    const radius = Math.round(6 + cyc.intensity * 8);

    for (let dr = -radius; dr <= radius; dr++) {
      for (let dc = -radius; dc <= radius; dc++) {
        const dist2 = dr * dr + dc * dc;
        if (dist2 > radius * radius) continue;
        const nr = row + dr;
        const nc = ((col + dc) % gs + gs) % gs;
        if (nr < 0 || nr >= gs) continue;
        const idx = nr * gs + nc;
        const t = Math.pow(1 - Math.sqrt(dist2) / radius, 1.5);
        const alpha = Math.round(t * 200 * cyc.intensity);
        if (cyc.type === 1) {
          // Tropical — deep red/orange core
          rgba[idx * 4 + 0] = Math.max(rgba[idx * 4 + 0], Math.round(255 * t));
          rgba[idx * 4 + 1] = Math.max(rgba[idx * 4 + 1], Math.round(60 * t));
          rgba[idx * 4 + 2] = 0;
          rgba[idx * 4 + 3] = Math.max(rgba[idx * 4 + 3], alpha);
        } else {
          // Extratropical — blue/white spiral
          rgba[idx * 4 + 0] = Math.max(rgba[idx * 4 + 0], Math.round(80 * t));
          rgba[idx * 4 + 1] = Math.max(rgba[idx * 4 + 1], Math.round(160 * t));
          rgba[idx * 4 + 2] = Math.max(rgba[idx * 4 + 2], Math.round(255 * t));
          rgba[idx * 4 + 3] = Math.max(rgba[idx * 4 + 3], alpha);
        }
      }
    }
  }

  return rgba;
}

async function refreshEventLayerTypes(): Promise<void> {
  try {
    const types = await api.fetchEventLayerTypes();
    shell.setEventLayerTypes(types);
  } catch {
    /* event layer types are non-critical */
  }
}

/** Data overlays that colour a single scalar field. */
const SCALAR_LAYERS: Record<string, {
  cached?: 'heightMap' | 'temperatureMap' | 'precipitationMap' | 'cloudCover';
  fetchMap: (signal?: AbortSignal) => Promise<Float32Array | Uint8Array>;
  toRgba: (data: Float32Array) => Uint8Array;
}> = {
  temperature: {
    cached: 'temperatureMap',
    fetchMap: api.getTemperatureMap,
    toRgba: (d) => buildScalarLayerRgba(d, temperatureColor, -40, 45, 180),
  },
  precipitation: {
    cached: 'precipitationMap',
    fetchMap: api.getPrecipitationMap,
    toRgba: (d) => buildScalarLayerRgba(d, precipitationColor, 0, 2500, 180),
  },
  clouds: {
    cached: 'cloudCover',
    fetchMap: async (signal) => (await api.getStateBundle(GRID_SIZE * GRID_SIZE, signal)).cloudCover,
    toRgba: (d) => buildScalarLayerRgba(d, cloudColor, 0, 255, 160),
  },
  biomass: {
    fetchMap: api.getBiomassMap,
    toRgba: (d) => buildScalarLayerRgba(d, biomassColor, 0, 12, 180),
  },
  biomatter: {
    fetchMap: api.getBiomatterMap,
    toRgba: (d) => buildScalarLayerRgba(d, biomatterColor, 0, 3, 185),
  },
  'organic-carbon': {
    fetchMap: api.getOrganicCarbonMap,
    toRgba: (d) => buildScalarLayerRgba(d, organicCarbonColor, 0, 5, 185),
  },
  topo: {
    cached: 'heightMap',
    fetchMap: api.getHeightMap,
    toRgba: buildTopoLayerRgba,
  },
};

/**
 * Fetch the data for a non-plate overlay and return a function that draws it.
 * Nothing is drawn here, so the caller can drop a response that arrives after
 * the user has moved on to another layer.
 */
async function fetchLayerPaint(layer: string, signal?: AbortSignal): Promise<() => void> {
  if (layer === 'weather') {
    const result = await api.getWeatherPattern(weatherMonth, signal);
    return () => {
      lastWeatherResult = result;
      renderer.updateColorMap(renderWeatherPattern(result), GRID_SIZE);
      if (shell.isWindActive()) {
        renderer.startWindAnimation(result.windU, result.windV, GRID_SIZE);
      }
    };
  }

  const scalar = SCALAR_LAYERS[layer];
  if (scalar) {
    const cached = scalar.cached && lastStateBundle?.[scalar.cached];
    const rgba = scalar.toRgba(await loadLayerMap(layer, cached, scalar.fetchMap, signal));
    return () => renderer.updateColorMap(rgba, GRID_SIZE);
  }

  if (layer === 'soil') {
    const soilData = await api.getSoilMap(signal);
    logLayerMapStats('soil', computeMapStats(soilData));
    const rgba = new Uint8Array(GRID_SIZE * GRID_SIZE * 4);
    for (let i = 0; i < soilData.length; i++) {
      const [r, g, b] = soilOrderColor(soilData[i]);
      rgba[i * 4] = r; rgba[i * 4 + 1] = g; rgba[i * 4 + 2] = b; rgba[i * 4 + 3] = 200;
    }
    return () => renderer.updateColorMap(rgba, GRID_SIZE);
  }

  // 'biome', and the fallback for unknown layers
  const [tempData, precipData] = await Promise.all([
    loadLayerMap('biome.temperature', lastStateBundle?.temperatureMap, api.getTemperatureMap, signal),
    loadLayerMap('biome.precipitation', lastStateBundle?.precipitationMap, api.getPrecipitationMap, signal),
  ]);
  return () => renderer.updateClimateMap(tempData, precipData, GRID_SIZE);
}

// Layers that replace each other when activated (only one visible at a time).
const MUTUALLY_EXCLUSIVE_LAYERS = [
  'plates', 'temperature', 'precipitation', 'biome', 'soil', 'clouds',
  'biomass', 'biomatter', 'organic-carbon', 'topo', 'weather',
] as const;

async function applyLayerToggle(layer: string, active: boolean): Promise<void> {
  if (layer === 'labels') {
    labelRenderer.setVisible(active);
    if (active) void refreshLabels();
    return;
  }

  // Issued by onLayerToggle; a newer toggle makes this one's response stale.
  const isLatest = layerRequests.observe();

  if (layer === 'plates') {
    if (active) await showPlateMaps(isLatest);
    if (!isLatest()) return;
    renderer.setPlateOverlayVisible(active);
  } else if (active) {
    activeDataLayers.add(layer);
    if (layer === 'weather') {
      if (!paused) {
        setSimPaused(true);
        weatherLayerPausedSim = true;
      }
      shell.showWeatherMonthSelector(weatherMonth);
    }
    const paint = await fetchLayerPaint(layer);
    if (!isLatest()) return;
    paint();
    renderer.setBiomeOverlayVisible(true);
  } else {
    activeDataLayers.delete(layer);
    if (layer === 'weather') {
      shell.hideWeatherMonthSelector();
      renderer.stopWindAnimation();
      lastWeatherResult = null;
      if (weatherLayerPausedSim) {
        weatherLayerPausedSim = false;
        setSimPaused(false);
      }
    }
    if (activeDataLayers.size === 0) {
      renderer.setBiomeOverlayVisible(false);
    }
  }

  if (active) {
    const legend = LAYER_LEGENDS[layer];
    if (legend) {
      if (layer === 'plates' && simTimeMa < plateTectonicsOnsetMa) {
        shell.showLayerLegend(
          plateLayerLegendTitle(plateTectonicsOnsetMa),
          legend.items,
        );
      } else {
        shell.showLayerLegend(legend.title, legend.items);
      }
    }
  } else {
    const otherActive = [...activeDataLayers].find(l => LAYER_LEGENDS[l]);
    if (otherActive) {
      const legend = LAYER_LEGENDS[otherActive];
      shell.showLayerLegend(legend.title, legend.items);
    } else if (shell.isLayerActive('plates')) {
      const legend = LAYER_LEGENDS.plates;
      shell.showLayerLegend(legend.title, legend.items);
    } else {
      shell.hideLayerLegend();
    }
  }
}

shell.onLayerToggle(async (layer: string, active: boolean) => {
  const exclusive = (MUTUALLY_EXCLUSIVE_LAYERS as readonly string[]).includes(layer);
  const isLatest = exclusive ? layerRequests.begin() : layerRequests.observe();
  try {
    if (active && exclusive) {
      for (const other of MUTUALLY_EXCLUSIVE_LAYERS) {
        if (other !== layer && shell.isLayerActive(other)) {
          shell.setLayerActive(other, false);
          await applyLayerToggle(other, false);
        }
      }
      if (!isLatest()) return;
    }
    await applyLayerToggle(layer, active);
  } catch (err) {
    if (!isLatest()) return;
    reportError(`Failed to toggle layer ${layer}:`, err);
    // Nothing was drawn: do not leave the button lit (or the sim paused by weather).
    if (active) {
      shell.setLayerActive(layer, false);
      await applyLayerToggle(layer, false);
    }
  }
});

// Re-fetch and display weather when month changes
shell.onWeatherMonthChange(async (month: number) => {
  weatherMonth = month;
  if (!activeDataLayers.has('weather')) return;
  const isLatest = layerRequests.begin();
  try {
    const paint = await fetchLayerPaint('weather');
    if (!isLatest()) return;
    paint();
    renderer.setBiomeOverlayVisible(true);
  } catch (err) {
    if (isLatest()) reportError('Weather month change failed:', err);
  }
});

shell.onCloudsToggle((visible) => renderer.setCloudsVisible(visible));

// Wind map toggle
shell.onWindToggle((active: boolean) => {
  if (active && lastWeatherResult) {
    renderer.startWindAnimation(lastWeatherResult.windU, lastWeatherResult.windV, GRID_SIZE);
  } else {
    renderer.stopWindAnimation();
  }
});

// ── Globe click handling ──────────────────────────────────────────────────────
// In draw mode: collect points for a cross-section path (pointerdown on canvas).
// Otherwise: inspect the clicked cell and show an info popup.

function handleGlobePick(x: number, y: number): void {
  const viewportEl = shell.getViewportElement();
  const latLon = renderer.screenToLatLon(
    x,
    y,
    viewportEl.clientWidth,
    viewportEl.clientHeight,
  );
  if (!latLon) return;

  if (drawModeActive) {
    drawPoints.push(latLon);

    if (drawPoints.length >= 2) {
      // Have enough points: leave draw mode and request the cross-section.
      crossSectionPath = drawPoints;
      drawModeActive = false;
      drawPoints = [];
      void refreshCrossSection();
    }
    syncDrawModeUi();
    return;
  }

  // Inspect mode: convert lat/lon → cell index → fetch info from backend
  const { lat, lon } = latLon;
  const normLon = (lon + 180) / 360;        // [0, 1]
  const normLat = (90 - lat) / 180;         // [0, 1], north = 0
  const col = Math.min(Math.floor(normLon * GRID_SIZE), GRID_SIZE - 1);
  const row = Math.min(Math.floor(normLat * GRID_SIZE), GRID_SIZE - 1);
  const cellIndex = row * GRID_SIZE + col;

  // Store for auto-refresh on subsequent advances.
  selectedCellIndex = cellIndex;
  selectedCellLat   = lat;
  selectedCellLon   = lon;

  inspectPanelVisible = true;
  refreshInspectCell({ force: true });
}

// pointerdown on the WebGL canvas — reliable in draw mode (orbit drag suppresses click).
renderer.getDomElement().addEventListener('pointerdown', (e: PointerEvent) => {
  if (!drawModeActive) return;
  e.preventDefault();
  const rect = shell.getViewportElement().getBoundingClientRect();
  handleGlobePick(e.clientX - rect.left, e.clientY - rect.top);
});

shell.onInspectClick((x: number, y: number) => {
  if (drawModeActive) return;
  handleGlobePick(x, y);
});

// Stop auto-refresh when the user closes the inspect panel (✕ in header).
appEl.addEventListener('click', (e) => {
  const btn = (e.target as HTMLElement).closest('button');
  if (!btn || btn.textContent !== '✕') return;
  const header = btn.parentElement;
  const title = header?.querySelector('span');
  if (title?.textContent === '📍 Cell Info') {
    inspectPanelVisible = false;
    inspectRequests.invalidate();
    inspectRefreshPending = false;
  }
});

// ── Wire UI callbacks ───────────────────────────────────────────────────────

/**
 * Give up on the current advance request. runSimTick() clears up and schedules
 * the next one once the cancelled fetch has settled.
 */
function abortSimRequest(): void {
  simRequestController?.abort();
  shell.setProgressText('');
  resetAgentStatuses();
}

shell.onAbortRequest(abortSimRequest);

shell.onNewPlanet(() => {
  doGeneratePlanet(randomSeed());
});

shell.onPauseToggle(() => {
  setSimPaused(!paused);

  // Clicking play while the weather layer is active deactivates it. The layer
  // must not un-pause again afterwards, so it no longer owns the pause.
  if (!paused && activeDataLayers.has('weather')) {
    weatherLayerPausedSim = false;
    shell.deactivateLayer('weather');
  }
});

shell.onRateChange((rate) => {
  simRate = Math.max(0.001, Math.min(100, rate));
});

shell.onSaveState(async () => {
  try {
    await api.takeSnapshot();
    shell.setLoadStateEnabled(true);
  } catch (err) {
    reportError('Save state failed:', err);
  }
});

shell.onLoadState(() => stateQueue.run(async (isCurrent) => {
  try {
    // Restore the most recent snapshot
    const info = await api.listSnapshots();
    if (info.count > 0) {
      await api.restoreSnapshot(Math.max(...info.times));
    }
    // Refresh even with nothing to restore: this may have superseded a "new
    // planet" that changed the backend but never got to update the display.
    if (!isCurrent()) return;
    await refreshDisplay(await api.getSimulationTime(), isCurrent);
  } catch (err) {
    reportError('Load state failed:', err);
  }
}));

// Wire first-person mode indicator
renderer.onCameraChange((isFirstPerson) => {
  shell.setFirstPersonMode(isFirstPerson);
});

// Wire log panel open callback
shell.onLogOpen(() => {
  refreshLogPanel();
});

// ── LLM Settings Panel wiring (Phase D3) ────────────────────────────────────

/** Waits between attempts to load the provider list (ms). */
const LLM_RETRY_DELAYS_MS = [1000, 3000];
let llmProvidersLoaded = false;

/** Fetch the provider list and populate the LLM panel. */
async function refreshLlmPanel(): Promise<void> {
  try {
    const providers = await withRetry(api.getLlmProviders, LLM_RETRY_DELAYS_MS);
    shell.setLlmProviders(providers);
    llmProvidersLoaded = true;
  } catch (err) {
    // Optional feature; opening the panel tries again.
    llmProvidersLoaded = false;
    if (!pageUnloading) console.warn('Failed to load LLM providers:', err);
  }
}

// Only when the last load failed: refreshing would discard a half-typed API key.
shell.onLlmPanelOpen(() => {
  if (!llmProvidersLoaded) void refreshLlmPanel();
});

// Wire provider selection / API-key apply
shell.onLlmSettingsChanged(async (provider, settings) => {
  try {
    await api.setLlmActive(provider, settings);
    // Refresh panel to reflect new active state
    await refreshLlmPanel();
  } catch (err) {
    reportError('Failed to set LLM provider:', err);
  }
});

let llmSetupProgress: EventSource | null = null;

// Wire local-provider setup flow
shell.onLlmSetup(async (provider) => {
  try {
    await api.startLlmSetup(provider);
    // Open SSE stream for progress events
    llmSetupProgress?.close();
    llmSetupProgress = api.openLlmSetupProgress(provider, (event) => {
      shell.showLlmSetupProgress(event);
      if (event.isComplete) {
        // Refresh provider list now that setup is done
        void refreshLlmPanel();
      }
    });
  } catch (err) {
    reportError(`LLM setup failed for ${provider}:`, err);
    shell.showLlmSetupProgress({
      step: 'Error',
      percentTotal: 0,
      detail: '',
      isComplete: false,
      isError: true,
      errorMessage: String(err),
    });
  }
});

// Fetch provider list once on startup so the panel is ready when opened
void refreshLlmPanel();

// ── Render loop ─────────────────────────────────────────────────────────────
// The render loop now only handles display and periodically asks the backend
// to advance the simulation and fetches updated state.

let lastTime = performance.now();
let frameCount = 0;
let fpsAccum = 0;

/** Active completion-driven sim poll timer (independent of rAF). */
let simPollTimer: ReturnType<typeof setTimeout> | null = null;

function scheduleSimTick(delayMs?: number): void {
  if (simPollTimer !== null) {
    clearTimeout(simPollTimer);
    simPollTimer = null;
  }
  const delay = delayMs ?? computeSimPollDelayMs(lastTickStats?.totalMs);
  simPollTimer = setTimeout(() => {
    simPollTimer = null;
    simTick();
  }, delay);
}

/** Restart the sim clock so time spent paused or loading is not simulated. */
function restartSimClock(): void {
  lastSimDispatchMs = performance.now();
  // A tick still in flight schedules the next one itself.
  if (!pendingSimRequest) scheduleSimTick(SIM_MIN_POLL_MS);
}

function setSimPaused(next: boolean): void {
  if (paused === next) return;
  paused = next;
  shell.setPaused(next);
  if (!next) restartSimClock();
}

/** Flag to prevent overlapping backend requests. */
let pendingSimRequest = false;
/** Timestamp (ms) when the current sim request was dispatched. */
let simRequestStartMs = 0;
/** AbortController for the in-flight simulation advance fetch. */
let simRequestController: AbortController | null = null;
/** Settles when the current tick, including its display refresh, is finished. */
let inFlightTick: Promise<void> = Promise.resolve();

/** Cell index of the currently pinned inspect cell (–1 = none). */
let selectedCellIndex = -1;
let selectedCellLat   = 0;
let selectedCellLon   = 0;

/** Whether the inspect panel is currently shown (false after user closes it). */
let inspectPanelVisible = false;
/** Wall-clock time of the last inspect API dispatch. */
let lastInspectRefreshMs = 0;
/** In-flight inspect request guard. */
let inspectRefreshPending = false;

/** Last tick timing stats for the log panel. */
let lastTickStats: api.TickStats | null = null;

/** Total ticks completed (from backend advance response). */
let totalTickCount = 0;
/** Last measured FPS from the render loop. */
let lastMeasuredFps = 0;

/** Re-fetch and display the pinned cell's inspection data. */
function refreshInspectCell(options?: { force?: boolean }): void {
  if (selectedCellIndex < 0) return;

  const force = options?.force ?? false;
  if (
    !force
    && !shouldAutoRefreshInspectCell(
      inspectPanelVisible,
      selectedCellIndex,
      performance.now(),
      lastInspectRefreshMs,
      inspectRefreshPending,
      INSPECT_REFRESH_INTERVAL_MS,
    )
  ) {
    return;
  }

  const lat = selectedCellLat;
  const lon = selectedCellLon;
  const cellIndex = selectedCellIndex;
  const isLatest = inspectRequests.begin();
  inspectRefreshPending = true;
  lastInspectRefreshMs = performance.now();

  api.inspectCell(cellIndex)
    .then((info) => {
      if (!isLatest()) return; // another cell was picked, or the panel was closed
      inspectRefreshPending = false;
      shell.showInspectPanel({
        lat,
        lon,
        elevation: info.height,
        crustThickness: info.crustThickness,
        rockType: getRockName(info.rockType),
        rockAge: info.rockAge,
        plateId: info.plateId,
        soilOrder: getSoilName(info.soilType) || 'None',
        soilDepth: info.soilDepth,
        temperature: info.temperature,
        precipitation: info.precipitation,
        biomass: info.biomass,
        biomatterDensity: info.biomatterDensity,
        organicCarbon: info.organicCarbon,
        reefPresent: info.reefPresent,
      });
    })
    .catch((err) => {
      if (!isLatest()) return;
      inspectRefreshPending = false;
      reportError('Cell inspect failed:', err);
    });
}

// ── Description Modal (Phase D5) ────────────────────────────────────────────

let cancelDescriptionStream: (() => void) | null = null;
const descriptionRequests = new LatestRequest();

/** Stop the stream and drop whatever is still on its way. */
function cancelDescription(): void {
  descriptionRequests.invalidate();
  cancelDescriptionStream?.();
  cancelDescriptionStream = null;
}

shell.onDescribeClose(cancelDescription);

shell.onDescribeOpen(() => {
  if (selectedCellIndex < 0) return;

  cancelDescription();
  const isLatest = descriptionRequests.begin();

  const cellIndex = selectedCellIndex;
  shell.showDescriptionModal();

  let receivedToken = false;
  let settled = false;

  const fallbackToBatch = (reason: unknown) => {
    if (settled || !isLatest()) return;
    settled = true;
    cancelDescriptionStream = null;
    console.warn('Description stream failed; falling back to batch response:', reason);
    shell.showDescriptionModal();
    api.describeCell(cellIndex)
      .then((resp) => {
        if (isLatest()) shell.populateDescriptionModal(resp);
      })
      .catch((err) => {
        if (!isLatest()) return;
        reportError('Description failed:', err);
        shell.showDescriptionError('Description generation failed. Check the backend logs for details.');
      });
  };

  cancelDescriptionStream = api.describeStream(
    cellIndex,
    (token) => {
      if (!isLatest()) return;
      receivedToken = true;
      shell.appendDescriptionToken(token);
    },
    () => {
      if (settled || !isLatest()) return;
      if (!receivedToken) {
        fallbackToBatch(new Error('Description stream ended without content'));
        return;
      }
      settled = true;
      cancelDescriptionStream = null;
    },
    fallbackToBatch,
  );
});

// ── Event Layer Overlay (Phase D6) ──────────────────────────────────────────

/** Event type on display, or null when the overlay is off. */
let activeEventLayer: string | null = null;
let lastEventLayerRefreshMs = 0;
/** Minimum ms between event-layer refreshes during simulation (the map is costly to build). */
const EVENT_LAYER_REFRESH_INTERVAL_MS = 5000;

async function refreshEventLayer(): Promise<void> {
  const eventType = activeEventLayer;
  const isLatest = eventLayerRequests.begin();
  if (eventType === null) {
    renderer.setEventLayerVisible(false);
    return;
  }
  lastEventLayerRefreshMs = performance.now();
  try {
    const values = await api.fetchEventLayerMap(eventType);
    if (!isLatest()) return;
    renderer.updateEventLayerMap(values, GRID_SIZE, eventType);
    renderer.setEventLayerVisible(true);
  } catch (err) {
    if (!isLatest()) return;
    reportError('Event layer fetch failed:', err);
    renderer.setEventLayerVisible(false);
  }
}

shell.onEventLayerChange((eventType: string | null) => {
  activeEventLayer = eventType || null;
  void refreshEventLayer();
});

// ── Agent status tracking ───────────────────────────────────────────────────
// Track the last known status of each simulation engine phase.  Updated via
// SignalR progress events and displayed in the clickable agent status panel.

/** Each agent's latest status: 'idle' | 'running' | 'done'. */
const agentStatuses: Record<string, 'idle' | 'running' | 'done'> = {
  'tectonic:advection':  'idle',
  'tectonic:collision':  'idle',
  'tectonic:boundaries': 'idle',
  'tectonic:dynamics':   'idle',
  'tectonic:volcanism':  'idle',
  surface:    'idle',
  atmosphere: 'idle',
  vegetation: 'idle',
  biomatter:  'idle',
};

function updateAgentStatuses(phase: string): void {
  if (phase === 'tectonic') {
    // Old-style "tectonic" phase — mark first sub-phase as running
    agentStatuses['tectonic:advection'] = 'running';
    agentStatuses['tectonic:collision'] = 'idle';
    agentStatuses['tectonic:boundaries'] = 'idle';
    agentStatuses['tectonic:dynamics'] = 'idle';
    agentStatuses['tectonic:volcanism'] = 'idle';
    agentStatuses.surface = 'idle';
    agentStatuses.atmosphere = 'idle';
    agentStatuses.vegetation = 'idle';
    agentStatuses.biomatter = 'idle';
  } else if (phase === 'tectonic:advection') {
    agentStatuses['tectonic:advection'] = 'done';
    agentStatuses['tectonic:collision'] = 'running';
  } else if (phase === 'tectonic:collision') {
    agentStatuses['tectonic:collision'] = 'done';
    agentStatuses['tectonic:boundaries'] = 'running';
  } else if (phase === 'tectonic:boundaries') {
    agentStatuses['tectonic:boundaries'] = 'done';
    agentStatuses['tectonic:dynamics'] = 'running';
  } else if (phase === 'tectonic:dynamics') {
    agentStatuses['tectonic:dynamics'] = 'done';
    agentStatuses['tectonic:volcanism'] = 'running';
  } else if (phase === 'tectonic:volcanism') {
    agentStatuses['tectonic:volcanism'] = 'done';
  } else if (phase === 'surface') {
    // Mark all tectonic sub-phases as done
    agentStatuses['tectonic:advection'] = 'done';
    agentStatuses['tectonic:collision'] = 'done';
    agentStatuses['tectonic:boundaries'] = 'done';
    agentStatuses['tectonic:dynamics'] = 'done';
    agentStatuses['tectonic:volcanism'] = 'done';
    agentStatuses.surface = 'running';
    agentStatuses.atmosphere = 'running';
    agentStatuses.vegetation = 'running';
  } else if (phase === 'biomatter') {
    agentStatuses.surface = 'done';
    agentStatuses.atmosphere = 'done';
    agentStatuses.vegetation = 'done';
    agentStatuses.biomatter = 'running';
  } else if (phase === 'complete') {
    agentStatuses.biomatter = 'done';
  } else {
    console.debug(`[agents] unknown phase: ${phase}`);
  }
  shell.updateAgentStatuses(agentStatuses);
  shell.setAdvancedProcessingStatus(agentStatuses);
}

function resetAgentStatuses(): void {
  for (const key of Object.keys(agentStatuses)) {
    agentStatuses[key] = 'idle';
  }
  shell.updateAgentStatuses(agentStatuses);
  shell.setAdvancedProcessingStatus(agentStatuses);
}

/** Update agent statuses based on last-tick timing stats so the panel shows which engines actually ran. */
function updateAgentStatusesFromStats(stats: api.TickStats | null): void {
  if (!stats) { resetAgentStatuses(); return; }
  agentStatuses['tectonic:advection']  = (stats.tectonicAdvectionMs ?? 0)  > 0 ? 'done' : 'idle';
  agentStatuses['tectonic:collision']  = (stats.tectonicCollisionMs ?? 0)  > 0 ? 'done' : 'idle';
  agentStatuses['tectonic:boundaries'] = (stats.tectonicBoundaryMs ?? 0)   > 0 ? 'done' : 'idle';
  agentStatuses['tectonic:dynamics']   = (stats.tectonicDynamicsMs ?? 0)   > 0 ? 'done' : 'idle';
  agentStatuses['tectonic:volcanism']  = (stats.tectonicVolcanismMs ?? 0)  > 0 ? 'done' : 'idle';
  agentStatuses.surface    = stats.surfaceMs     > 0 ? 'done' : 'idle';
  agentStatuses.atmosphere = stats.atmosphereMs  > 0 ? 'done' : 'idle';
  agentStatuses.vegetation = stats.vegetationMs  > 0 ? 'done' : 'idle';
  agentStatuses.biomatter  = stats.biomatterMs   > 0 ? 'done' : 'idle';
  shell.updateAgentStatuses(agentStatuses);
}

/** Refresh the log panel with current timing stats and recent events. */
function refreshLogPanel(): void {
  api.getEvents(20)
    .then((events) => {
      shell.updateLogPanel(lastTickStats, events, totalTickCount);
    })
    .catch(() => {
      shell.updateLogPanel(lastTickStats, [], totalTickCount);
    });
}

// ── SignalR connection for real-time progress events ────────────────────────
// We connect to the SignalR hub to receive engine-phase progress events that
// the backend broadcasts while processing each simulation tick.  The main
// simulation loop still drives advances via the REST API; SignalR is used
// only for lightweight status feedback.
const PHASE_LABELS: Record<string, string> = {
  tectonic:              '⛰ Tectonic\u2026',
  'tectonic:advection':  '⛰ Advection\u2026',
  'tectonic:collision':  '⛰ Collision\u2026',
  'tectonic:boundaries': '⛰ Boundaries\u2026',
  'tectonic:dynamics':   '⛰ Dynamics\u2026',
  'tectonic:volcanism':  '🌋 Volcanism\u2026',
  surface:               '🌊 Surface\u2026',
  biomatter:             '🌿 Biomatter\u2026',
  complete:              '',
};

const simSocket = api.createSimulationSocket({
  onConnected: (event) => {
    // Also fires on reconnect. If the backend started late, restarted or was given
    // another planet meanwhile, what is on screen is no longer what it is running.
    if (event.seed !== displayedSeed && !stateQueue.busy) {
      void loadPlanet();
    }
    if (event.plateTectonicsOnsetMa !== undefined) {
      applyPlateTectonicsRegime(event.plateTectonicsOnsetMa, event.timeMa);
    }
    // When the hub sends compute info on connection, update the toolbar indicator.
    if (event.computeMode !== undefined && event.computeDevice !== undefined) {
      shell.setComputeMode(event.computeMode === 'GPU', event.computeDevice, event.computeMemoryMb ?? 0, renderer.getWebGLRendererInfo());
    }
  },
  onProgress: (event) => {
    // Only update progress text while an advance is in flight, to avoid
    // late-arriving SignalR messages overwriting the cleared state after the
    // REST response has already been processed.
    if (pendingSimRequest && !stateQueue.busy) {
      shell.setProgressText(PHASE_LABELS[event.phase] ?? '');
    }
    updateAgentStatuses(event.phase);
  },
  onTick: (event) => {
    if (!stateQueue.busy) setSimTimeFromBackend(event.timeMa);
  },
  onFeaturesUpdated: (event) => {
    // Phase L6: merge changed labels into the renderer's cache.
    // We do a full refresh via the REST endpoint to ensure consistency;
    // the SignalR payload is used only to trigger the refresh.
    if (labelRenderer.isVisible() && event.labels.length > 0) {
      void refreshLabels();
    }
  },
  // S8: Handle incremental height-map updates pushed mid-tick.
  // This allows the globe to show terrain changes (tectonic collision, erosion)
  // before the full tick completes, giving visual feedback during long ticks.
  onIncrementalStateData: (event) => {
    // Ignore stale mid-tick updates, and those of a planet about to be replaced.
    if (!pendingSimRequest || stateQueue.busy) return;
    try {
      const heightMap = new Float32Array(event.heightMap);
      if (heightMap.length === GRID_SIZE * GRID_SIZE) {
        renderer.updateHeightMap(heightMap, GRID_SIZE);
      }
    } catch {
      // Non-critical: if the incremental update fails, the full bundle
      // will arrive at the end of the tick anyway.
    }
  },
});

// Connect with a short retry delay — the backend may not be ready immediately.
setTimeout(() => simSocket.connect(), 500);
window.addEventListener('pagehide', () => simSocket.disconnect());
window.addEventListener('pageshow', (e) => {
  if (e.persisted) simSocket.connect(); // restored from the back/forward cache
});

// ── Simulation tick loop (completion-driven setTimeout, independent of rAF) ─
// Schedules the next advance after each request completes so poll rate tracks
// backend tick duration (lastTickStats.totalMs). setTimeout keeps sim running
// when the tab is hidden (rAF is paused by browsers for hidden tabs).

/** Wall-clock timestamp when the previous advance was dispatched. */
let lastSimDispatchMs = performance.now();

function simTick(): void {
  // Whoever clears these conditions schedules the next tick.
  if (pendingSimRequest || paused || stateQueue.busy) return;

  const nowMs = performance.now();
  const deltaMa = computeAdvanceDeltaMa(nowMs, lastSimDispatchMs, simRate);
  lastSimDispatchMs = nowMs;
  if (deltaMa <= 0 || displayedSeed === null) {
    scheduleSimTick(SIM_MIN_POLL_MS);
    return;
  }

  inFlightTick = runSimTick(deltaMa);
}

/** Advance the backend once and refresh the display. Never rejects. */
async function runSimTick(deltaMa: number): Promise<void> {
  // False once a new planet or restore has been requested: from then on this
  // tick's results describe a state that is being thrown away.
  const isCurrent = stateQueue.observe();
  const controller = new AbortController();
  const { signal } = controller;

  pendingSimRequest = true;
  simRequestStartMs = performance.now();
  simRequestController = controller;

  shell.setProgressText('⏳ Advancing…');
  // Mark all agents as running immediately so the panel shows activity during the request.
  for (const key of Object.keys(agentStatuses)) {
    agentStatuses[key] = 'running';
  }
  shell.updateAgentStatuses(agentStatuses);

  try {
    const result = await api.advanceSimulation(deltaMa, signal);
    if (!isCurrent()) return;
    const advanceWallMs = Math.round(performance.now() - simRequestStartMs);

    setSimTimeFromBackend(result.timeMa);
    shell.setTimelineCursor(4500 + simTimeMa);
    shell.setProgressText('');
    if (result.tickCount !== undefined) {
      totalTickCount = result.tickCount;
    }

    // P0-1: No new tick from this request — skip bundle + perf telemetry. Time and
    // tick count are still synced above (concurrent tick may have advanced state).
    if (result.skipped) {
      resetAgentStatuses();
      return;
    }

    if (result.stats) {
      lastTickStats = result.stats;
    }
    // Use stats from response to update the agent panel with last-tick timing.
    updateAgentStatusesFromStats(lastTickStats);

    // Push tick stats into the advanced log view history for charting.
    if (lastTickStats) {
      shell.pushTickHistory(lastTickStats, totalTickCount);
    }

    // Refresh the log panel if it's open.
    if (shell.isLogPanelOpen) {
      refreshLogPanel();
    }

    // Fetch updated height+temperature+precipitation in a single request.
    const bundleStart = performance.now();
    const bundle = await api.getStateBundle(GRID_SIZE * GRID_SIZE, signal);
    if (!isCurrent()) return;
    const bundleWallMs = Math.round(performance.now() - bundleStart);
    showStateBundle(bundle);

    // P1-3: Throttled auto-refresh — panel visible + pinned cell + interval elapsed.
    refreshInspectCell();

    // Re-render the active data overlay so it reflects the new state.
    const overlayStart = performance.now();
    await refreshActiveOverlay(isCurrent, signal);
    if (!isCurrent()) return;
    const overlayWallMs = Math.round(performance.now() - overlayStart);

    if (shell.isLayerActive('plates')) {
      await showPlateMaps(isCurrent, signal);
      if (!isCurrent()) return;
    }

    if (labelRenderer.isVisible() && result.stats?.featureDetectionRan) {
      void refreshLabels();
    }

    // Refresh event-layer type list and overlay (new deposits may appear after ticks).
    void refreshEventLayerTypes();
    if (
      activeEventLayer !== null
      && performance.now() - lastEventLayerRefreshMs >= EVENT_LAYER_REFRESH_INTERVAL_MS
    ) {
      void refreshEventLayer();
    }

    api.reportClientPerf('client_advance_cycle', {
      deltaMa,
      tickCount: totalTickCount,
      timeMa: simTimeMa,
      simRate,
      paused,
      advanceWallMs,
      bundleWallMs,
      overlayWallMs,
      totalClientWallMs: advanceWallMs + bundleWallMs + overlayWallMs,
      fps: lastMeasuredFps,
      activeLayerCount: activeDataLayers.size,
      stats: lastTickStats,
    });
  } catch (err) {
    // The user aborted, or the state was replaced and this tick no longer matters.
    if (signal.aborted || !isCurrent()) return;
    reportError('Simulation advance failed:', err);
    shell.setProgressText('');
    resetAgentStatuses();
  } finally {
    pendingSimRequest = false;
    simRequestController = null;
    if (!isCurrent()) {
      shell.setProgressText('');
      resetAgentStatuses();
    }
    // When paused or replacing the state, resuming restarts the loop.
    if (!paused && !stateQueue.busy) scheduleSimTick();
  }
}

function loop(now: number): void {
  requestAnimationFrame(loop);

  const dtMs = now - lastTime;
  lastTime = now;

  // Freeze detection: warn when a sim request is taking too long
  if (pendingSimRequest && !simRequestController?.signal.aborted) {
    const elapsedSec = Math.round((performance.now() - simRequestStartMs) / 1000);
    if (elapsedSec >= 60) {
      abortSimRequest();
    } else if (elapsedSec >= 15) {
      shell.setProgressText(`⚠️ Frozen? (${elapsedSec}s) — click to abort`);
    }
  }

  // FPS counter (update roughly every 500 ms)
  frameCount++;
  fpsAccum += dtMs;
  if (fpsAccum >= 500) {
    lastMeasuredFps = Math.round((frameCount / fpsAccum) * 1000);
    shell.setFps(lastMeasuredFps);
    frameCount = 0;
    fpsAccum = 0;
  }

  renderer.render();

  // Phase L5: update label positions after the 3D render so the camera matrix is current.
  if (labelRenderer.isVisible()) {
    labelRenderer.update(
      renderer.getCamera(),
      viewportEl.clientWidth,
      viewportEl.clientHeight,
      renderer.getCameraDistance(),
    );
  }
}

requestAnimationFrame(loop);

// ── Window resize ───────────────────────────────────────────────────────────

function onResize(): void {
  const w = viewportEl.clientWidth;
  const h = viewportEl.clientHeight;
  if (w > 0 && h > 0) {
    renderer.resize(w, h);
  }
}

window.addEventListener('resize', onResize);
// Initial size sync
onResize();

// ── Startup ─────────────────────────────────────────────────────────────────
// Last, so that everything above is initialised. The sim loop starts by itself
// once the planet has loaded.
applyViewFromURL();
void startSession();
