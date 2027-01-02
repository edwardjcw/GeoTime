// ─── Backend API Client ─────────────────────────────────────────────────────
// Communicates with the C# .NET backend for all simulation calculations.
// The frontend only handles display (Three.js rendering, UI) and sends
// commands to the backend.
// Supports REST, binary (MessagePack) endpoints, and WebSocket streaming.

import { decodeNumberArray } from './msgpack';
import { createHubSocket, type SimulationEventHandler } from './simulation-socket';

export type { SimulationEventHandler } from './simulation-socket';

const API_BASE = import.meta.env.VITE_API_BASE ?? 'http://localhost:5000';

export interface GenerateResult {
  seed: number;
  plateCount: number;
  hotspotCount: number;
  timeMa: number;
  plateTectonicsOnsetMa?: number;
  plateTectonicsActive?: boolean;
}

export interface TickStats {
  tectonicMs: number;
  surfaceMs: number;
  atmosphereMs: number;
  vegetationMs: number;
  biomatterMs: number;
  totalMs: number;
  // Tectonic sub-phase timing
  tectonicAdvectionMs?: number;
  tectonicCollisionMs?: number;
  tectonicBoundaryMs?: number;
  tectonicDynamicsMs?: number;
  tectonicVolcanismMs?: number;
  tectonicTotalMs?: number;
  /** True when at least one GPU kernel ran this tick. */
  isGpuActive?: boolean;
  adaptiveResolutionUsed?: boolean;
  adaptiveDownsampleMs?: number;
  adaptiveUpsampleMs?: number;
  featureDetectionRan?: boolean;
  featureDetectionMs?: number;
  eventDepositionMs?: number;
  eventsThisTick?: number;
}

export interface AdvanceResult {
  timeMa: number;
  tickCount?: number;
  /** True when the advance was a no-op because a previous tick is still running. */
  skipped?: boolean;
  stats?: TickStats;
}

export interface SimulationTimeResult {
  timeMa: number;
  seed: number;
  plateTectonicsOnsetMa?: number;
  plateTectonicsActive?: boolean;
}

export interface CellInspection {
  cellIndex: number;
  height: number;
  crustThickness: number;
  rockType: number;
  rockAge: number;
  plateId: number;
  soilType: number;
  soilDepth: number;
  temperature: number;
  precipitation: number;
  biomass: number;
  biomatterDensity: number;
  organicCarbon: number;
  reefPresent: boolean;
}

export interface CrossSectionProfile {
  samples: Array<{
    distanceKm: number;
    surfaceElevation: number;
    crustThicknessKm: number;
    soilType: number;
    soilDepthM: number;
    layers: Array<{
      rockType: number;
      ageDeposited: number;
      thickness: number;
      dipAngle: number;
      dipDirection: number;
      deformation: number;
      unconformity: boolean;
      soilHorizon: number;
      formationName: number;
    }>;
  }>;
  totalDistanceKm: number;
  pathPoints: Array<{ lat: number; lon: number }>;
  deepEarthZones: Array<{
    name: string;
    topKm: number;
    bottomKm: number;
    rockType: number;
  }>;
}

export interface GeoLogEntry {
  timeMa: number;
  type: string;
  description: string;
  location?: { lat: number; lon: number };
}

export interface SnapshotInfo {
  count: number;
  times: number[];
}

export interface SimulationTickEvent {
  timeMa: number;
  step: number;
  totalSteps: number;
}

/** A compact label descriptor returned by /api/state/features/labels. */
export interface FeatureLabel {
  id: string;
  name: string;
  /** Feature type enum name, e.g. "Continent", "Ocean", "MountainRange". */
  type: string;
  centerLat: number;
  centerLon: number;
  /** Maximum camera distance (globe radius = 1) at which this label is visible. */
  zoomLevel: number;
  status: string;
  /** Historical names this feature (or its ancestors) was formerly known by. */
  formerNames: string[];
}

async function send<T>(
  method: 'POST' | 'PUT',
  path: string,
  body?: unknown,
  signal?: AbortSignal,
): Promise<T> {
  const res = await fetch(`${API_BASE}${path}`, {
    method,
    headers: { 'Content-Type': 'application/json' },
    body: body ? JSON.stringify(body) : undefined,
    signal,
  });
  if (!res.ok) throw new Error(`API error ${res.status}: ${await res.text()}`);
  return res.json();
}

function post<T>(path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  return send('POST', path, body, signal);
}

async function get<T>(path: string, signal?: AbortSignal): Promise<T> {
  const res = await fetch(`${API_BASE}${path}`, { signal });
  if (!res.ok) throw new Error(`API error ${res.status}: ${await res.text()}`);
  return res.json();
}

async function getBinary(path: string, signal?: AbortSignal): Promise<ArrayBuffer> {
  const res = await fetch(`${API_BASE}${path}`, {
    headers: { Accept: 'application/x-msgpack' },
    signal,
  });
  if (!res.ok) throw new Error(`API error ${res.status}: ${await res.text()}`);
  return res.arrayBuffer();
}

/**
 * Fetch a per-cell map from its MessagePack endpoint, falling back to the JSON
 * endpoint if the binary one is missing or returns something unexpected.
 */
async function getMap<T extends Float32Array | Uint16Array>(
  name: string,
  create: (length: number) => T,
  signal?: AbortSignal,
): Promise<T> {
  try {
    return decodeNumberArray(await getBinary(`/api/state/${name}/binary`, signal), create);
  } catch (err) {
    if (signal?.aborted) throw err;
    const values = await get<number[]>(`/api/state/${name}`, signal);
    const out = create(values.length);
    out.set(values);
    return out;
  }
}

const float32 = (length: number) => new Float32Array(length);
const uint16 = (length: number) => new Uint16Array(length);

/** Fire-and-forget client timing/event report for the backend session log. */
export function reportClientPerf(event: string, data: Record<string, unknown>): void {
  void fetch(`${API_BASE}/api/diagnostics/client-event`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ event, data }),
  }).catch(() => {/* diagnostics must not affect simulation */});
}

export interface DiagnosticsSessionInfo {
  logPath: string;
}

export async function getDiagnosticsSession(): Promise<DiagnosticsSessionInfo> {
  return get('/api/diagnostics/session');
}

// ── Public API (REST) ───────────────────────────────────────────────────────

export interface PlanetStatus {
  exists: boolean;
  seed: number;
  timeMa: number;
  plateTectonicsOnsetMa?: number;
  plateTectonicsActive?: boolean;
}

export async function getPlanetStatus(): Promise<PlanetStatus> {
  return get('/api/planet/status');
}

export async function generatePlanet(
  seed: number = 0,
  plateTectonicsOnsetGa?: number,
): Promise<GenerateResult> {
  const body: { seed: number; plateTectonicsOnsetGa?: number } = { seed };
  if (plateTectonicsOnsetGa !== undefined && plateTectonicsOnsetGa > 0) {
    body.plateTectonicsOnsetGa = plateTectonicsOnsetGa;
  }
  return post('/api/planet/generate', body);
}

export async function advanceSimulation(deltaMa: number, signal?: AbortSignal): Promise<AdvanceResult> {
  return post('/api/simulation/advance', { deltaMa }, signal);
}

export async function getSimulationStats(): Promise<TickStats & { timeMa: number }> {
  return get('/api/simulation/stats');
}

export async function getSimulationTime(): Promise<SimulationTimeResult> {
  return get('/api/simulation/time');
}

/** Result from /api/simulation/compute-info – describes the active compute backend. */
export interface ComputeInfoResult {
  mode: 'CPU' | 'GPU';
  deviceName: string;
  acceleratorType: string;
  isGpu: boolean;
  /** On-device memory in megabytes; 0 when not available. A dedicated GPU will report much more memory than integrated graphics. */
  memoryMb: number;
}

/** Fetch the active compute backend info (GPU/CPU) from the server. */
export async function getComputeInfo(): Promise<ComputeInfoResult> {
  return get('/api/simulation/compute-info');
}

export function getHeightMap(signal?: AbortSignal): Promise<Float32Array> {
  return getMap('heightmap', float32, signal);
}

export function getPlateMap(signal?: AbortSignal): Promise<Uint16Array> {
  return getMap('platemap', uint16, signal);
}

export function getTemperatureMap(signal?: AbortSignal): Promise<Float32Array> {
  return getMap('temperaturemap', float32, signal);
}

export function getPrecipitationMap(signal?: AbortSignal): Promise<Float32Array> {
  return getMap('precipitationmap', float32, signal);
}

export function getBiomassMap(signal?: AbortSignal): Promise<Float32Array> {
  return getMap('biomassmap', float32, signal);
}

export function getBiomatterMap(signal?: AbortSignal): Promise<Float32Array> {
  return getMap('biomattermap', float32, signal);
}

export function getOrganicCarbonMap(signal?: AbortSignal): Promise<Float32Array> {
  return getMap('organiccarbonmap', float32, signal);
}

// The backend has no binary endpoint for the suture, soil and event-layer maps.

export async function getSutureMap(signal?: AbortSignal): Promise<Uint8Array> {
  return Uint8Array.from(await get<number[]>('/api/state/suturemap', signal));
}

export async function getSoilMap(signal?: AbortSignal): Promise<Uint8Array> {
  return Uint8Array.from(await get<number[]>('/api/state/soilmap', signal));
}

/** Fetch compact label descriptors for all active geographic features. */
export async function fetchFeatureLabels(): Promise<FeatureLabel[]> {
  return get('/api/state/features/labels');
}

export async function getPlates(): Promise<unknown[]> {
  return get('/api/state/plates');
}

export async function getHotspots(): Promise<unknown[]> {
  return get('/api/state/hotspots');
}

export async function getAtmosphere(): Promise<unknown> {
  return get('/api/state/atmosphere');
}

export async function getEvents(count?: number): Promise<GeoLogEntry[]> {
  const params = count ? `?count=${count}` : '';
  return get(`/api/state/events${params}`);
}

export async function inspectCell(cellIndex: number): Promise<CellInspection> {
  return get(`/api/state/inspect/${cellIndex}`);
}

export async function getCrossSection(
  points: Array<{ lat: number; lon: number }>,
): Promise<CrossSectionProfile> {
  return post('/api/crosssection', { points });
}

// ── State Bundle (everything the globe draws, in one round-trip) ─────────────

/** Decoded response of /api/state/bundle/binary. All maps are row-major, one value per cell. */
export interface StateBundle {
  heightMap: Float32Array;
  temperatureMap: Float32Array;
  precipitationMap: Float32Array;
  /** Plant mass; 255 is 40 kg/m². */
  biomass: Uint8Array;
  /** Ice on land; 255 is 50 m or more. */
  landIce: Uint8Array;
  /** RockType that shows at the surface: the uppermost bed, or the basement. */
  rockType: Uint8Array;
  /** Soil depth; 255 is 2 m or more. */
  soil: Uint8Array;
  /** Share of the sky under cloud; 255 is all of it. */
  cloudCover: Uint8Array;
  /** Discharge of the river in each cell: 40 steps per factor of ten, from 1 m³/s. */
  riverFlow: Uint8Array;
  /** Neighbour it flows to, 0 to 8 by row from the north-west; 255 for none. */
  riverDirection: Uint8Array;
  /** Lake depth in metres, at most 255. */
  lakeDepth: Uint8Array;
  /** Wind (m/s) eastward and northward, in quarters, with calm at 128. */
  windU: Uint8Array;
  windV: Uint8Array;
  /** CloudGenus: 0 for none, 1 cirrus to 10 cumulonimbus. */
  cloudType: Uint8Array;
  /** Gases in the air: shares of today's pressure. */
  oxygen: number;
  carbonDioxide: number;
  methane: number;
  /** Time (Ma, negative before the present). */
  timeMa: number;
  /** A number drawn from the planet's seed, for patterns of its own. */
  pattern: number;
}

/**
 * Fetch the state bundle. Layout: the three float32 maps, the eleven byte maps, then five float32,
 * in the order of {@link StateBundle}.
 *
 * @param cellCount - Total number of grid cells (gridSize × gridSize).
 */
export async function getStateBundle(cellCount: number, signal?: AbortSignal): Promise<StateBundle> {
  const buf = await getBinary('/api/state/bundle/binary', signal);
  const floatBytes = cellCount * Float32Array.BYTES_PER_ELEMENT;
  const expected = floatBytes * 3 + cellCount * 11 + 20;
  if (buf.byteLength !== expected) {
    throw new Error(`State bundle is ${buf.byteLength} bytes, expected ${expected}`);
  }
  const floats = (index: number) => new Float32Array(buf, floatBytes * index, cellCount);
  const bytes = (index: number) => new Uint8Array(buf, floatBytes * 3 + cellCount * index, cellCount);
  const tail = new DataView(buf, expected - 20);
  return {
    heightMap: floats(0),
    temperatureMap: floats(1),
    precipitationMap: floats(2),
    biomass: bytes(0),
    landIce: bytes(1),
    rockType: bytes(2),
    soil: bytes(3),
    cloudCover: bytes(4),
    riverFlow: bytes(5),
    riverDirection: bytes(6),
    lakeDepth: bytes(7),
    windU: bytes(8),
    windV: bytes(9),
    cloudType: bytes(10),
    oxygen: tail.getFloat32(0, true),
    carbonDioxide: tail.getFloat32(4, true),
    methane: tail.getFloat32(8, true),
    timeMa: tail.getFloat32(12, true),
    pattern: tail.getFloat32(16, true),
  };
}

// ── Weather Pattern ──────────────────────────────────────────────────────────

export interface WeatherPatternResult {
  month: number;
  windU: number[];
  windV: number[];
  oceanCurrentU: number[];
  oceanCurrentV: number[];
  jetStreamIntensity: number[];
  frontIntensity: number[];
  /** 0=none 1=ITCZ 2=polar 3=subtropical 4=orographic */
  frontType: number[];
  cyclonePositions: Array<{ lat: number; lon: number; intensity: number; type: number }>;
}

export async function getWeatherPattern(month: number, signal?: AbortSignal): Promise<WeatherPatternResult> {
  // Backend expects 1-based month (1 = January … 12 = December)
  return get(`/api/weather/monthly?month=${month + 1}`, signal);
}

// ── Snapshot Management ─────────────────────────────────────────────────────

export async function takeSnapshot(): Promise<{ timeMa: number; snapshotCount: number }> {
  return post('/api/snapshots/take');
}

export async function listSnapshots(): Promise<SnapshotInfo> {
  return get('/api/snapshots');
}

export async function restoreSnapshot(
  targetTimeMa: number,
): Promise<{ restoredTimeMa: number; targetTimeMa: number }> {
  return post('/api/snapshots/restore', { targetTimeMa });
}

export async function getSnapshotDelta(
  fromTimeMa: number,
  toTimeMa: number,
): Promise<ArrayBuffer> {
  return getBinary(`/api/snapshots/delta?fromTimeMa=${fromTimeMa}&toTimeMa=${toTimeMa}`);
}

// ── WebSocket (SignalR) Client ───────────────────────────────────────────────

/** Creates a self-reconnecting connection to the simulation hub. */
export function createSimulationSocket(handlers: SimulationEventHandler) {
  return createHubSocket(`${API_BASE.replace(/^http/, 'ws')}/hubs/simulation`, handlers);
}

// ── LLM Provider API (Phase D3) ─────────────────────────────────────────────

/** A single LLM provider descriptor returned by GET /api/llm/providers. */
export interface LlmProviderInfo {
  name: string;
  displayName: string;
  isAvailable: boolean;
  needsSetup: boolean;
  activeModel: string | null;
  statusMessage: string;
  isActive: boolean;
}

/** The active provider summary returned by GET /api/llm/active. */
export interface LlmActiveInfo {
  provider: string;
  model: string | null;
  baseUrl: string | null;
  hasApiKey: boolean;
}

/** Config payload sent with PUT /api/llm/active. */
export interface LlmProviderSettings {
  apiKey?: string;
  model?: string;
  baseUrl?: string;
}

/** Fetch all registered LLM providers with their current availability status. */
export async function getLlmProviders(): Promise<LlmProviderInfo[]> {
  return get('/api/llm/providers');
}

/** Fetch the current active provider name and its settings. */
export async function getLlmActive(): Promise<LlmActiveInfo> {
  return get('/api/llm/active');
}

/** Change the active provider (and optionally update its config) at runtime. */
export async function setLlmActive(
  provider: string,
  settings?: LlmProviderSettings,
): Promise<{ provider: string }> {
  return send('PUT', '/api/llm/active', { provider, settings: settings ?? null });
}

/** Trigger the setup flow for a local provider (Ollama or LlamaSharp). */
export async function startLlmSetup(provider: string): Promise<void> {
  await post(`/api/llm/setup/${provider}`);
}

/**
 * Open an EventSource streaming setup progress for a local provider.
 * Returns the EventSource so the caller can close it when done.
 */
export function openLlmSetupProgress(
  provider: string,
  onProgress: (event: LlmSetupProgressEvent) => void,
): EventSource {
  const url = `${API_BASE}/api/llm/setup/${provider}/progress`;
  const es  = new EventSource(url);
  es.onmessage = (e) => {
    try {
      const data = JSON.parse(e.data) as LlmSetupProgressEvent;
      onProgress(data);
      if (data.isComplete || data.isError) es.close();
    } catch {/* ignore malformed events */}
  };
  es.onerror = () => {
    // The browser retries dropped streams itself; CLOSED means it gave up.
    if (es.readyState !== EventSource.CLOSED) return;
    onProgress({
      step: 'Error',
      percentTotal: 0,
      detail: '',
      isComplete: false,
      isError: true,
      errorMessage: 'Lost the connection to the setup progress stream.',
    });
  };
  return es;
}

/** One progress event streamed from GET /api/llm/setup/{provider}/progress. */
export interface LlmSetupProgressEvent {
  step: string;
  percentTotal: number;
  detail: string;
  isComplete: boolean;
  isError: boolean;
  errorMessage: string | null;
}

// ── Description API (Phase D5) ──────────────────────────────────────────────

/** One stat row returned by POST /api/describe. */
export interface DescriptionStat {
  label: string;
  value: string;
}

/** One stratigraphic summary row returned by POST /api/describe. */
export interface StratigraphicSummaryRow {
  age: string;
  thickness: string;
  rockType: string;
  eventNote: string;
}

/** One history timeline entry returned by POST /api/describe. */
export interface HistoryTimelineEntry {
  simTick: number;
  event: string;
  name: string;
}

/** Full response from POST /api/describe. */
export interface DescriptionResponse {
  title: string;
  subtitle: string;
  paragraphs: string[];
  stats: DescriptionStat[];
  stratigraphicSummary: StratigraphicSummaryRow[];
  historyTimeline: HistoryTimelineEntry[];
  providerUsed: string;
}

/** Request a geological description for the given cell index. */
export async function describeCell(cellIndex: number): Promise<DescriptionResponse> {
  return post<DescriptionResponse>('/api/describe', { cellIndex });
}

/**
 * Open a streaming description via SSE. Returns an EventSource.
 * Each event has `{ token: string }`. A final event has `{ done: true }`.
 */
export function describeStream(
  cellIndex: number,
  onToken: (token: string) => void,
  onDone: () => void,
  onError?: (error: unknown) => void,
): () => void {
  // Use fetch+ReadableStream for POST SSE
  const controller = new AbortController();
  let completed = false;

  const finish = () => {
    if (completed) return;
    completed = true;
    onDone();
  };

  const fail = (error: unknown) => {
    if (completed || controller.signal.aborted) return;
    completed = true;
    if (onError) {
      onError(error);
    } else {
      onDone();
    }
  };

  fetch(`${API_BASE}/api/describe/stream`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ cellIndex }),
    signal: controller.signal,
  }).then(async (resp) => {
    if (!resp.ok) throw new Error(`Description stream failed with HTTP ${resp.status}`);
    if (!resp.body) throw new Error('Description stream response had no body');

    const reader = resp.body.getReader();
    const decoder = new TextDecoder();
    let buf = '';
    while (true) {
      const { done, value } = await reader.read();
      if (done) break;
      buf += decoder.decode(value, { stream: true });
      const parts = buf.split('\n\n');
      buf = parts.pop() ?? '';
      for (const part of parts) {
        const line = part
          .split(/\r?\n/)
          .filter((entry) => entry.startsWith('data:'))
          .map((entry) => entry.replace(/^data:\s?/, ''))
          .join('\n');
        if (!line.trim()) continue;
        try {
          const obj = JSON.parse(line) as { token?: string; done?: boolean };
          if (obj.done) { finish(); return; }
          if (obj.token) onToken(obj.token);
        } catch {/* ignore */}
      }
    }
    finish();
  }).catch((error) => fail(error));
  return () => controller.abort();
}

// ── Event Layer Map API (Phase D6) ─────────────────────────────────────────

/** Fetch a float[] scalar field of event-layer thickness per cell. */
export async function fetchEventLayerMap(
  eventType: string,
): Promise<number[]> {
  return get<number[]>(`/api/state/eventlayermap?eventType=${encodeURIComponent(eventType)}`);
}

/** Fetch the list of LayerEventType values present on the planet. */
export async function fetchEventLayerTypes(): Promise<string[]> {
  return get<string[]>('/api/state/eventlayermap/types');
}
