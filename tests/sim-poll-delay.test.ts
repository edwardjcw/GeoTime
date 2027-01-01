// Unit tests for the sim loop timing helpers: adaptive poll delay and step size.

import { describe, it, expect } from 'vitest';
import {
  SIM_DEFAULT_POLL_MS,
  SIM_MAX_DELTA_MA,
  SIM_MAX_STEP_WALL_MS,
  SIM_MIN_POLL_MS,
  computeAdvanceDeltaMa,
  computeSimPollDelayMs,
} from '../src/sim-loop';

describe('computeAdvanceDeltaMa', () => {
  it('covers the wall time since the last dispatch at the current rate', () => {
    expect(computeAdvanceDeltaMa(1500, 1000, 0.01)).toBeCloseTo(0.005);
  });

  it('caps the step after a slow tick, a throttled tab or a laptop sleep', () => {
    const cap = (SIM_MAX_STEP_WALL_MS / 1000) * 0.01;
    expect(computeAdvanceDeltaMa(18_000, 0, 0.01)).toBeCloseTo(cap);
    expect(computeAdvanceDeltaMa(8 * 3_600_000, 0, 0.01)).toBeCloseTo(cap);
  });

  it('never asks for more than the backend accepts', () => {
    expect(computeAdvanceDeltaMa(5000, 0, 100)).toBe(SIM_MAX_DELTA_MA);
  });

  it('returns 0 when there is nothing to simulate', () => {
    expect(computeAdvanceDeltaMa(1000, 1000, 1)).toBe(0);
    expect(computeAdvanceDeltaMa(1000, 2000, 1)).toBe(0);
    expect(computeAdvanceDeltaMa(2000, 1000, Number.NaN)).toBe(0);
  });
});

describe('P0-2 — adaptive sim poll delay', () => {
  it('uses default delay when no stats are available', () => {
    expect(computeSimPollDelayMs(null)).toBe(SIM_DEFAULT_POLL_MS);
    expect(computeSimPollDelayMs(undefined)).toBe(SIM_DEFAULT_POLL_MS);
    expect(computeSimPollDelayMs(0)).toBe(SIM_DEFAULT_POLL_MS);
  });

  it('scales delay by tick duration with a safety factor', () => {
    expect(computeSimPollDelayMs(2400)).toBe(2520);
    expect(computeSimPollDelayMs(3448)).toBe(3620);
  });

  it('never schedules below the minimum poll interval', () => {
    expect(computeSimPollDelayMs(50)).toBe(SIM_MIN_POLL_MS);
    expect(computeSimPollDelayMs(100)).toBe(SIM_MIN_POLL_MS);
  });

  it('handles non-finite values with the default delay', () => {
    expect(computeSimPollDelayMs(Number.NaN)).toBe(SIM_DEFAULT_POLL_MS);
    expect(computeSimPollDelayMs(Number.POSITIVE_INFINITY)).toBe(SIM_DEFAULT_POLL_MS);
  });
});
