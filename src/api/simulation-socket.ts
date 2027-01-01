// ─── WebSocket (SignalR) Client ─────────────────────────────────────────────
// Speaks the SignalR JSON protocol over a raw WebSocket, reconnecting with
// exponential backoff until disconnect() is called.

import type { FeatureLabel, GenerateResult, SimulationTickEvent } from './backend-client';

export type SimulationEventHandler = {
  onTick?: (event: SimulationTickEvent) => void;
  onAdvanceComplete?: (event: { timeMa: number }) => void;
  onPlanetGenerated?: (event: GenerateResult) => void;
  onHeightMapData?: (data: number[]) => void;
  onTemperatureMapData?: (data: number[]) => void;
  onPrecipitationMapData?: (data: number[]) => void;
  onBiomassMapData?: (data: number[]) => void;
  onPlateMapData?: (data: number[]) => void;
  /** Rec 8: raw float32 state bundle pushed after each advance step. */
  onStateBundleData?: (data: ArrayBuffer) => void;
  onConnected?: (event: {
    timeMa: number;
    seed: number;
    plateTectonicsOnsetMa?: number;
    plateTectonicsActive?: boolean;
    computeMode?: string;
    computeDevice?: string;
    computeMemoryMb?: number;
  }) => void;
  onDisconnected?: () => void;
  /** Called when the backend reports a simulation engine phase (tectonic, surface, biomatter, complete). */
  onProgress?: (event: { phase: string; step?: number; totalSteps?: number; timeMa?: number }) => void;
  /** Phase L6: called when one or more feature labels changed after a tick. */
  onFeaturesUpdated?: (event: { tick: number; labels: FeatureLabel[] }) => void;
  /** S8: Incremental height-only state data pushed mid-tick for visual feedback. */
  onIncrementalStateData?: (event: { phase: string; heightMap: ArrayBuffer }) => void;
};

const RECORD_SEPARATOR = '\x1e';
const RECONNECT_BASE_MS = 1000;
const RECONNECT_MAX_MS = 30_000;
/**
 * The server drops a client it has not heard from for 30 s. It sends something
 * itself at least every 15 s, so answering its traffic keeps us alive without a
 * timer that browsers would throttle in hidden tabs.
 */
const PING_INTERVAL_MS = 10_000;
/** Treat the connection as dead when the server has been silent this long. */
const SERVER_TIMEOUT_MS = 45_000;

/** Delay before reconnect attempt number `attempt` (0-based). */
export function reconnectDelayMs(attempt: number): number {
  return Math.min(RECONNECT_MAX_MS, RECONNECT_BASE_MS * 2 ** attempt);
}

/** SignalR's JSON protocol sends byte[] as base64; accept raw buffers too. */
function toArrayBuffer(value: unknown): ArrayBuffer | null {
  if (value instanceof ArrayBuffer) return value;
  if (value instanceof Uint8Array) return value.slice().buffer as ArrayBuffer;
  if (typeof value === 'string') {
    return Uint8Array.from(atob(value), (c) => c.charCodeAt(0)).buffer as ArrayBuffer;
  }
  return null;
}

/** Creates a connection to the simulation hub at `url` (ws:// or wss://). */
export function createHubSocket(url: string, handlers: SimulationEventHandler) {
  let ws: WebSocket | null = null;
  let connected = false;
  let attempt = 0;
  let lastPingMs = 0;
  let reconnectTimer: ReturnType<typeof setTimeout> | undefined;
  let serverTimer: ReturnType<typeof setTimeout> | undefined;

  function dispatch(target: string, args: unknown[]): void {
    // Payload shapes are defined by the hub; see SimulationHub.cs.
    const arg = args[0] as any;
    switch (target) {
      case 'Connected': handlers.onConnected?.(arg); break;
      case 'SimulationTick': handlers.onTick?.(arg); break;
      case 'SimulationAdvanceComplete': handlers.onAdvanceComplete?.(arg); break;
      case 'SimulationProgress': handlers.onProgress?.(arg); break;
      case 'PlanetGenerated': handlers.onPlanetGenerated?.(arg); break;
      case 'HeightMapData': handlers.onHeightMapData?.(arg); break;
      case 'TemperatureMapData': handlers.onTemperatureMapData?.(arg); break;
      case 'PrecipitationMapData': handlers.onPrecipitationMapData?.(arg); break;
      case 'BiomassMapData': handlers.onBiomassMapData?.(arg); break;
      case 'PlateMapData': handlers.onPlateMapData?.(arg); break;
      case 'FeaturesUpdated': handlers.onFeaturesUpdated?.(arg); break;
      case 'StateBundleData': {
        const data = toArrayBuffer(arg);
        if (data) handlers.onStateBundleData?.(data);
        break;
      }
      case 'IncrementalStateData': {
        const heightMap = toArrayBuffer(arg?.heightMap);
        if (heightMap) handlers.onIncrementalStateData?.({ phase: arg.phase ?? '', heightMap });
        break;
      }
    }
  }

  function clearTimers(): void {
    clearTimeout(reconnectTimer);
    clearTimeout(serverTimer);
    reconnectTimer = undefined;
    serverTimer = undefined;
  }

  /** Detach from the current socket and retry later. */
  function handleClose(socket: WebSocket): void {
    if (socket !== ws) return;
    const wasConnected = connected;
    ws = null;
    connected = false;
    clearTimers();
    reconnectTimer = setTimeout(connect, reconnectDelayMs(attempt++));
    if (wasConnected) handlers.onDisconnected?.();
  }

  function connect(): void {
    if (ws) return;
    clearTimers();

    const socket = new WebSocket(url);
    ws = socket;

    const armServerTimeout = () => {
      clearTimeout(serverTimer);
      serverTimer = setTimeout(() => {
        // close() can take a long time to fire onclose on a dead link.
        handleClose(socket);
        socket.close();
      }, SERVER_TIMEOUT_MS);
    };
    armServerTimeout();

    socket.onopen = () => {
      if (socket !== ws) return;
      socket.send(JSON.stringify({ protocol: 'json', version: 1 }) + RECORD_SEPARATOR);
      lastPingMs = Date.now();
    };

    socket.onmessage = (event) => {
      if (socket !== ws) return;
      armServerTimeout();

      for (const raw of (event.data as string).split(RECORD_SEPARATOR).filter(Boolean)) {
        try {
          const msg = JSON.parse(raw);
          if (!connected) {
            // The first record is the handshake response: {} or { error }.
            if (msg.error) {
              console.warn('Simulation hub rejected the handshake:', msg.error);
              socket.close();
              return;
            }
            connected = true;
            attempt = 0;
          } else if (msg.type === 1 && msg.target) {
            dispatch(msg.target, msg.arguments ?? []);
          }
        } catch {
          // Ignore malformed messages
        }
      }

      if (connected && Date.now() - lastPingMs >= PING_INTERVAL_MS) {
        lastPingMs = Date.now();
        socket.send(JSON.stringify({ type: 6 }) + RECORD_SEPARATOR);
      }
    };

    socket.onclose = () => handleClose(socket);
  }

  function invoke(method: string, ...args: unknown[]) {
    if (!ws || !connected) return;
    ws.send(
      JSON.stringify({ type: 1, target: method, arguments: args }) + RECORD_SEPARATOR,
    );
  }

  return {
    connect,
    /** Close the connection and stop reconnecting. */
    disconnect: () => {
      const socket = ws;
      ws = null;
      connected = false;
      attempt = 0;
      clearTimers();
      socket?.close();
    },
    get isConnected() {
      return connected;
    },
    generatePlanet: (seed: number) => invoke('GeneratePlanet', seed),
    advanceSimulation: (deltaMa: number, steps = 1) =>
      invoke('AdvanceSimulation', deltaMa, steps),
    requestHeightMap: () => invoke('RequestHeightMap'),
    requestTemperatureMap: () => invoke('RequestTemperatureMap'),
    requestPrecipitationMap: () => invoke('RequestPrecipitationMap'),
    requestBiomassMap: () => invoke('RequestBiomassMap'),
    requestPlateMap: () => invoke('RequestPlateMap'),
    /** Rec 8: ask the hub to push a binary state bundle (height+temp+precip). */
    requestStateBundleBinary: () => invoke('RequestStateBundleBinary'),
  };
}
