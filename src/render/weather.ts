// What the simulation says about the air, in the form that the sky and clouds are drawn from.

import type { StateBundle } from '../api/backend-client';
import { CALM, WIND_STEPS } from './landforms';

type Rgb = [number, number, number];

// ── Air ──────────────────────────────────────────────────────────────────────

/** Sunlight lost on the way straight down through each part of the air, for red, green and blue. */
export interface Air {
  /** Scattered by gas, which makes skies blue. */
  gas: Rgb;
  /** Swallowed by ozone and by organic haze. */
  absorbed: Rgb;
  /** Light from the whole sky on level ground at noon. */
  skylight: Rgb;
  /** Brightness of the Sun against today's. */
  sun: number;
  /** Rusty iron in the sea, from 0 to 1. */
  seaIron: number;
}

/** Scattering by today's air, and the light of its sky. */
const GAS_TODAY: Rgb = [0.049, 0.115, 0.281];
const SKYLIGHT_TODAY: Rgb = [0.055, 0.085, 0.14];
/** Ozone swallows a little orange light (Chappuis band), which keeps twilight blue. */
const OZONE: Rgb = [0.02, 0.027, 0.002];
/** Thick haze of hydrocarbons, as on Titan: it swallows blue light and lets red through. */
const ORGANIC_HAZE: Rgb = [0.10, 0.28, 0.75];
const NITROGEN = 0.78;
/** One CO₂ molecule scatters this many times as much light as one of nitrogen or oxygen. */
const CO2_SCATTERING = 2.5;

const ramp = (from: number, to: number, x: number): number => {
  const t = Math.min(1, Math.max(0, (x - from) / (to - from)));
  return t * t * (3 - 2 * t);
};
const perColour = (f: (c: number) => number): Rgb => [f(0), f(1), f(2)];

/** How the air of a given age and make-up treats light. Gas amounts are shares of today's pressure. */
export function airOf(oxygen: number, carbonDioxide: number, methane: number, timeMa: number): Air {
  // Molecules over each place: pressure divided by their mean weight.
  const all = NITROGEN + oxygen + carbonDioxide;
  const meanWeight = (28 * NITROGEN + 32 * oxygen + 44 * carbonDioxide) / all;
  const amount = ((NITROGEN + oxygen + CO2_SCATTERING * carbonDioxide) * 28.8) / meanWeight / 0.99;
  // Ozone forms from oxygen, and has nearly its full thickness from a hundredth of today's level on.
  const ozone = ramp(-5, -2.5, Math.log10(Math.max(oxygen, 1e-9)));
  // Sunlight turns methane into haze where there is about a tenth as much of it as of CO₂.
  const haze = ramp(0.1, 0.3, methane / Math.max(carbonDioxide, 1e-9)) * ramp(1e-5, 1e-3, methane);
  const gas = perColour((c) => GAS_TODAY[c] * amount);
  const absorbed = perColour((c) => OZONE[c] * ozone + ORGANIC_HAZE[c] * haze);
  const scattered = (depth: number) => 1 - Math.exp(-0.5 * depth);
  return {
    gas, absorbed,
    skylight: perColour((c) => SKYLIGHT_TODAY[c] * (scattered(gas[c]) / scattered(GAS_TODAY[c]) + 0.5 * haze * (1 - 0.3 * c))
      * Math.exp(-0.5 * (absorbed[c] - OZONE[c]))),
    sun: sunBrightness(timeMa),
    // Iron stays dissolved and rusts in the sea until oxygen reaches the deep water.
    seaIron: 1 - ramp(-4, -2, Math.log10(Math.max(oxygen, 1e-9))),
  };
}

/** The Sun began at 72% of today's brightness (Gough, 1981); the backend's climate uses the same law. */
export const sunBrightness = (timeMa: number): number => 1 / (1 - (0.4 * timeMa) / 4570);

// ── Clouds ───────────────────────────────────────────────────────────────────

/** For each CloudGenus: how far it breaks up into heaps (0 for a sheet), and how dense it is. */
const KINDS: ReadonlyArray<readonly [number, number]> = [
  [0.5, 0.8],  // none
  [0.3, 0.4], [0.7, 0.45], [0.05, 0.4],   // cirrus, cirrocumulus, cirrostratus
  [0.75, 0.7], [0.1, 0.75], [0.15, 1],    // altocumulus, altostratus, nimbostratus
  [0.7, 0.8], [0.05, 0.8],                // stratocumulus, stratus
  [1, 0.9], [0.85, 1],                    // cumulus, cumulonimbus
];

/** Cover, heaps and density of cloud for each cell, a byte each, and a spare. */
export function cloudKinds({ cloudCover, cloudType }: StateBundle): Uint8Array {
  const out = new Uint8Array(cloudCover.length * 4);
  for (let i = 0; i < cloudCover.length; i++) {
    const [heaps, density] = KINDS[cloudType[i]] ?? KINDS[0];
    out.set([cloudCover[i], Math.round(255 * heaps), Math.round(255 * density), 255], i * 4);
  }
  return out;
}

/** Wind for each cell: eastward and northward, in quarters of a m/s with calm at 128. */
export function windBytes({ windU, windV }: StateBundle): Uint8Array {
  const out = new Uint8Array(windU.length * 4);
  for (let i = 0; i < windU.length; i++) out.set([windU[i], windV[i], 0, 255], i * 4);
  return out;
}
export const WIND_BYTE_MS = 255 / WIND_STEPS, WIND_BYTE_CALM = CALM / 255;

export const STORM_COUNT = 16;
const TROPICAL = 4;

/**
 * Where storms stand: direction from the globe's centre, and reach (radians). Lows of the middle latitudes
 * live on the contrast between warm and cold air, and tropical cyclones on sea warmer than 26.5 °C. Both
 * need moist air. Chance picks among the likely places, the same ones each time for a given map.
 */
export function storms(state: StateBundle, size: number): Array<[number, number, number, number]> {
  const { temperatureMap: temp, heightMap: height, cloudCover } = state;
  let seed = (Math.floor(state.pattern) * 7919 + Math.round(-state.timeMa * 10) * 31 + 1) >>> 0;
  const random = () => {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 2 ** 32;
  };
  const step = Math.max(1, Math.floor(size / 128)), reachCells = 2 * step;
  const found: Array<[number, number, number, number]> = [];

  const place = (south: boolean, count: number, tropical: boolean) => {
    const spots: number[] = [], sums: number[] = [];
    let sum = 0;
    for (let row = reachCells; row < size - reachCells; row += step) {
      const lat = 90 - ((row + 0.5) / size) * 180;
      if (lat < 0 !== south) continue;
      const away = Math.abs(lat);
      // Near the equator the planet's turning is too weak to spin air up.
      if (tropical ? away < 7 || away > 25 : away < 30 || away > 65) continue;
      const area = Math.cos((lat * Math.PI) / 180);
      for (let col = 0; col < size; col += step) {
        const i = row * size + col;
        let chance: number;
        if (tropical) chance = height[i] < 0 ? Math.max(0, temp[i] - 26.5) : 0;
        else {
          const north = temp[i - reachCells * size] - temp[i + reachCells * size];
          const west = temp[row * size + ((col - reachCells + size) % size)], east = temp[row * size + ((col + reachCells) % size)];
          chance = (north ** 2 + ((east - west) / (2 * area)) ** 2) * (height[i] < 0 ? 1 : 0.3);
        }
        chance *= area * (0.1 + cloudCover[i] / 255);
        if (chance <= 0) continue;
        sum += chance;
        spots.push(i);
        sums.push(sum);
      }
    }
    for (let tries = 0, placed = 0; sum > 0 && placed < count && tries < 20 * count; tries++) {
      const pick = random() * sum, i = spots[sums.findIndex((s) => s >= pick)];
      const lat = Math.PI * (0.5 - (Math.floor(i / size) + 0.5) / size), lon = 2 * Math.PI * (((i % size) + 0.5) / size - 0.5);
      const at = [Math.cos(lat) * Math.cos(lon), Math.sin(lat), Math.cos(lat) * Math.sin(lon)];
      const reach = tropical ? 0.05 + 0.03 * random() : 0.10 + 0.08 * random();
      // Storms keep clear of each other.
      if (found.some((o) => Math.hypot(o[0] - at[0], o[1] - at[1], o[2] - at[2]) < 1.6 * (o[3] + reach))) continue;
      found.push([at[0], at[1], at[2], reach]);
      placed++;
    }
  };
  for (const south of [false, true]) {
    place(south, (STORM_COUNT - TROPICAL) / 2, false);
    place(south, TROPICAL / 2, true);
  }
  while (found.length < STORM_COUNT) found.push([0, 1, 0, 0]);
  return found;
}
