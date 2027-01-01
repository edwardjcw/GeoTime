// Ports used by the E2E run. Override them to run several copies in parallel.

function port(name: string, fallback: number): number {
  const raw = process.env[name];
  if (!raw) return fallback;
  const value = Number(raw);
  if (!Number.isInteger(value) || value < 1 || value > 65535) {
    throw new Error(`${name} must be a port number, got "${raw}"`);
  }
  return value;
}

export const apiPort = port('GEOTIME_E2E_API_PORT', 5000);
export const webPort = port('GEOTIME_E2E_WEB_PORT', 4173);
export const apiBase = `http://127.0.0.1:${apiPort}`;
export const webBase = `http://127.0.0.1:${webPort}`;
