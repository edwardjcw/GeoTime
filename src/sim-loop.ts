// ─── Simulation Loop Helpers ────────────────────────────────────────────────
// Pure timing decisions used by the completion-driven sim loop in main.ts.

/** Minimum delay between simulation advance attempts (ms). */
export const SIM_MIN_POLL_MS = 200;
/** Safety margin over last measured backend tick duration. */
export const SIM_POLL_FACTOR = 1.05;
/** Default poll delay before first tick stats are known. */
export const SIM_DEFAULT_POLL_MS = 500;
/**
 * Most wall-clock time a single advance may cover. When ticks take longer than
 * this (or the tab was throttled, or the machine slept) the simulation runs
 * slower than the requested rate instead of taking ever larger steps.
 */
export const SIM_MAX_STEP_WALL_MS = 2000;
/** Largest step (Ma) a single request may ask for; the backend caps at the same value. */
export const SIM_MAX_DELTA_MA = 100;

/** Compute the next sim poll delay from the last backend tick duration. */
export function computeSimPollDelayMs(lastTotalMs: number | null | undefined): number {
  if (lastTotalMs == null || lastTotalMs <= 0 || !Number.isFinite(lastTotalMs)) {
    return SIM_DEFAULT_POLL_MS;
  }
  return Math.max(SIM_MIN_POLL_MS, Math.round(lastTotalMs * SIM_POLL_FACTOR));
}

/**
 * Simulated time (Ma) the next advance should cover, given the wall-clock time
 * since the previous dispatch and the rate in Ma per second. Returns 0 when
 * there is nothing to simulate.
 */
export function computeAdvanceDeltaMa(
  nowMs: number,
  lastDispatchMs: number,
  rateMaPerSec: number,
): number {
  const dtMs = Math.min(nowMs - lastDispatchMs, SIM_MAX_STEP_WALL_MS);
  const deltaMa = (dtMs / 1000) * rateMaPerSec;
  if (!Number.isFinite(deltaMa) || deltaMa <= 0) return 0;
  return Math.min(deltaMa, SIM_MAX_DELTA_MA);
}

/** Minimum ms between auto-refresh inspect API calls during simulation. */
export const INSPECT_REFRESH_INTERVAL_MS = 5000;

/** Whether a throttled auto-refresh should run after a non-skipped advance. */
export function shouldAutoRefreshInspectCell(
  panelVisible: boolean,
  cellIndex: number,
  nowMs: number,
  lastRefreshMs: number,
  pending: boolean,
  intervalMs: number,
): boolean {
  if (cellIndex < 0) return false;
  if (!panelVisible) return false;
  if (pending) return false;
  if (nowMs - lastRefreshMs < intervalMs) return false;
  return true;
}
