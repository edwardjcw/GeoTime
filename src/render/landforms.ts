// What the simulation says about the land, in the form that the fine terrain is drawn from.

import { RockType } from '../shared/types';
import type { StateBundle } from '../api/backend-client';

/**
 * Strength of rock against its average, which sets how steep slopes can stand. Granite and lava hold
 * cliffs; shale and loess slump into low hills.
 */
const STRENGTH: Partial<Record<RockType, number>> = {
  [RockType.MET_QUARTZITE]: 1.5, [RockType.IGN_GRANITE]: 1.35, [RockType.MET_GNEISS]: 1.35,
  [RockType.IGN_GABBRO]: 1.35, [RockType.IGN_DIORITE]: 1.3, [RockType.IGN_SYENITE]: 1.3,
  [RockType.IGN_BASALT]: 1.2, [RockType.IGN_PILLOW_BASALT]: 1.2, [RockType.IGN_KOMATIITE]: 1.2,
  [RockType.IGN_ANDESITE]: 1.2, [RockType.IGN_DACITE]: 1.2, [RockType.IGN_RHYOLITE]: 1.2,
  [RockType.SED_IRONSTONE]: 1.2, [RockType.SED_CHERT]: 1.2, [RockType.SED_DOLOSTONE]: 1.1,
  [RockType.SED_SHALE]: 0.6, [RockType.SED_MUDSTONE]: 0.6, [RockType.SED_OIL_SHALE]: 0.6,
  [RockType.SED_SILTSTONE]: 0.7, [RockType.SED_TILLITE]: 0.7, [RockType.SED_CHALK]: 0.7,
  [RockType.SED_LOESS]: 0.5, [RockType.SED_REGOLITH]: 0.5, [RockType.SED_PEAT]: 0.4,
  [RockType.SED_EVAPORITE]: 0.5, [RockType.IGN_TUFF]: 0.7, [RockType.IGN_PYROCLASTIC]: 0.7,
  [RockType.IGN_PUMICE]: 0.5,
};

const ramp = (from: number, to: number, x: number): number => {
  const t = Math.min(1, Math.max(0, (x - from) / (to - from)));
  return t * t * (3 - 2 * t);
};

export interface Landform {
  /** Height of hills against those of average rock. */
  rugged: number;
  /** 0 for crags, 1 for slopes without any small hills. */
  smooth: number;
  /** Share of full-grown dunes. */
  dunes: number;
}

/** Form of a cell of land from its rock, soil (m), ice cover (0-1), plants (kg/m²) and climate. */
export function landform(rock: RockType, soilM: number, ice: number, plantsKg: number,
  tempC: number, precipMm: number, windMs: number): Landform {
  // Creep rounds soil-covered hills; frost-free bare rock keeps its edges.
  const creep = 0.5 * ramp(0.1, 1.5, soilM);
  // Wind piles sand up only where it is dry, loose and bare. Ice sheets bury everything.
  const evaporation = Math.max(0, 60 * (tempC + 5));
  const dry = evaporation > 0 ? 1 - ramp(0.15, 0.35, precipMm / evaporation) : 0;
  const bare = 1 - ramp(0.2, 1.5, plantsKg);
  // Gusts move sand even where the yearly mean wind is calm, as between the trades and the westerlies.
  const gusts = 0.5 + 0.5 * ramp(1, 4, windMs);
  const dunes = dry * bare * (1 - ice) * gusts * ramp(0.02, 0.3, soilM);
  return {
    rugged: (STRENGTH[rock] ?? 1) * (1 - 0.95 * ice) * (1 - 0.5 * dunes),
    smooth: Math.max(creep, 0.9 * ice),
    dunes,
  };
}

/** Rows of bytes for the terrain: ruggedness (128 is average), smoothness, dunes, and a spare. */
export function landforms(state: StateBundle): Uint8Array {
  const out = new Uint8Array(state.heightMap.length * 4);
  for (let i = 0; i < state.heightMap.length; i++) {
    const { rugged, smooth, dunes } = landform(state.rockType[i], (state.soil[i] / 255) * 2, state.landIce[i] / 255,
      (state.biomass[i] / 255) * 40, state.temperatureMap[i], state.precipitationMap[i],
      Math.hypot(state.windU[i] - CALM, state.windV[i] - CALM) / WIND_STEPS);
    out.set([Math.min(255, Math.round(128 * rugged)), Math.round(255 * smooth), Math.round(255 * dunes), 255], i * 4);
  }
  return out;
}

/** Wind bytes: quarters of a metre per second, calm at 128. */
export const CALM = 128, WIND_STEPS = 4;

/** Rivers and lakes of each cell: flow, direction, lake depth, and a spare. */
export function waters({ riverFlow, riverDirection, lakeDepth }: StateBundle): Uint8Array {
  const out = new Uint8Array(riverFlow.length * 4);
  for (let i = 0; i < riverFlow.length; i++) out.set([riverFlow[i], riverDirection[i], lakeDepth[i], 255], i * 4);
  return out;
}
