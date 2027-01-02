// Colours of the ground as seen from orbit: rock, soil, plants, snow and ice.

import { RockType } from '../shared/types';
import type { StateBundle } from '../api/backend-client';

type Rgb = readonly [number, number, number];

const mix = (a: Rgb, b: Rgb, t: number): Rgb =>
  [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];

/** 0 below `from`, 1 above `to`, smooth in between. Also works downwards. */
function ramp(from: number, to: number, x: number): number {
  const t = Math.min(1, Math.max(0, (x - from) / (to - from)));
  return t * t * (3 - 2 * t);
}

// ── Rock ─────────────────────────────────────────────────────────────────────
// Weathered rock, as on satellite photographs: lava is dark, granite and lime are light.

const LAVA: Rgb = [84, 79, 76];
const ANDESITE: Rgb = [116, 109, 102];
const GRANITE: Rgb = [156, 143, 127];
const SANDSTONE: Rgb = [176, 150, 115];
const SHALE: Rgb = [127, 119, 108];
const LIMESTONE: Rgb = [184, 176, 158];
const SCHIST: Rgb = [129, 122, 115];

const ROCK_COLORS: Rgb[] = [];
const paint = (color: Rgb, rocks: RockType[]) => rocks.forEach((r) => { ROCK_COLORS[r] = color; });
paint(LAVA, [RockType.IGN_BASALT, RockType.IGN_GABBRO, RockType.IGN_OBSIDIAN, RockType.IGN_PERIDOTITE,
  RockType.IGN_KOMATIITE, RockType.IGN_PILLOW_BASALT, RockType.SED_COAL, RockType.SED_PEAT]);
paint(ANDESITE, [RockType.IGN_ANDESITE, RockType.IGN_DACITE, RockType.IGN_DIORITE, RockType.IGN_PYROCLASTIC]);
paint(GRANITE, [RockType.IGN_GRANITE, RockType.IGN_RHYOLITE, RockType.IGN_SYENITE, RockType.IGN_PUMICE,
  RockType.IGN_TUFF, RockType.MET_GNEISS, RockType.MET_QUARTZITE, RockType.SED_ARKOSE]);
paint(SANDSTONE, [RockType.SED_SANDSTONE, RockType.SED_CONGLOMERATE, RockType.SED_BRECCIA, RockType.SED_LOESS,
  RockType.SED_SILTSTONE, RockType.SED_LATERITE, RockType.SED_REGOLITH, RockType.SED_IRONSTONE]);
paint(SHALE, [RockType.SED_SHALE, RockType.SED_MUDSTONE, RockType.SED_TURBIDITE, RockType.SED_GREYWACKE,
  RockType.SED_TILLITE, RockType.SED_OIL_SHALE, RockType.SED_CHERT]);
paint(LIMESTONE, [RockType.SED_LIMESTONE, RockType.SED_DOLOSTONE, RockType.SED_CHALK, RockType.SED_EVAPORITE,
  RockType.SED_DIATOMITE, RockType.SED_CALICHE, RockType.MET_MARBLE]);

// ── Soil ─────────────────────────────────────────────────────────────────────

const ASH_GREY: Rgb = [112, 107, 97];      // iron that never met oxygen
const DESERT_SAND: Rgb = [204, 172, 124];
const TROPICAL_RED: Rgb = [158, 91, 58];   // iron rust, in warm wet climates
const TEMPERATE_BROWN: Rgb = [128, 102, 74];

/** Colour of bare soil. Iron in it rusts once the air holds oxygen, about a thousandth of today's. */
export function soilColor(tempC: number, precipMm: number, oxygen: number): Rgb {
  const wet = ramp(150, 900, precipMm);
  const moist = mix(TEMPERATE_BROWN, TROPICAL_RED, ramp(12, 24, tempC));
  const rusty = mix(DESERT_SAND, moist, wet);
  return mix(ASH_GREY, rusty, ramp(-5, -2.5, Math.log10(Math.max(oxygen, 1e-9))));
}

// ── Plants ───────────────────────────────────────────────────────────────────

const GRASS: Rgb = [136, 130, 78];
const WOODLAND: Rgb = [84, 99, 52];
const RAINFOREST: Rgb = [38, 66, 32];
const CONIFERS: Rgb = [55, 74, 52];

/** Plants (kg/m²) hide the ground: grass in part, forest all of it. */
export const plantCover = (biomass: number): number => 1 - Math.exp(-biomass / 2.5);

export function plantColor(tempC: number, biomass: number): Rgb {
  const warm = mix(mix(GRASS, WOODLAND, ramp(1, 9, biomass)), RAINFOREST, ramp(9, 28, biomass));
  const cold = mix(GRASS, CONIFERS, ramp(0.5, 6, biomass));
  return mix(cold, warm, ramp(2, 12, tempC));
}

// ── Ice ──────────────────────────────────────────────────────────────────────

/**
 * Share of a place under snow or sea ice through the year, from its yearly mean temperature. The
 * simulation's climate counts ice over the same range when it works out how much sunlight returns.
 */
export const snowShare = (tempC: number): number => ramp(0, -10, tempC);

/**
 * Continue land data two cells out to sea, as far as the smooth blending of colours reaches. Without
 * this every coast would fade towards the bare ground of the sea cells beside it.
 */
function extendLandSeaward({ heightMap, biomass, soil, rockType }: StateBundle, size: number) {
  let maps = [biomass, soil, rockType];
  let known = Uint8Array.from(heightMap, (h) => (h > 0 ? 1 : 0));
  for (let pass = 0; pass < 2; pass++) {
    const nextMaps = maps.map((m) => m.slice());
    const nextKnown = known.slice();
    for (let i = 0; i < known.length; i++) {
      if (known[i]) continue;
      const row = Math.floor(i / size);
      const col = i % size;
      let count = 0, plants = 0, depth = 0, rock = 0;
      for (let r = Math.max(0, row - 1); r <= Math.min(size - 1, row + 1); r++) {
        for (let c = col - 1; c <= col + 1; c++) {
          const n = r * size + ((c + size) % size);
          if (!known[n]) continue;
          count++;
          plants += maps[0][n];
          depth += maps[1][n];
          rock = maps[2][n];
        }
      }
      if (count === 0) continue;
      nextKnown[i] = 1;
      nextMaps[0][i] = plants / count;
      nextMaps[1][i] = depth / count;
      nextMaps[2][i] = rock;
    }
    maps = nextMaps;
    known = nextKnown;
  }
  return { biomass: maps[0], soil: maps[1], rockType: maps[2] };
}

/** Ground colour for every cell, with the share of snow or ice in the alpha byte. */
export function groundColors(state: StateBundle, size: number): Uint8Array {
  const { temperatureMap, precipitationMap, landIce, oxygen } = state;
  const { biomass, soil, rockType } = extendLandSeaward(state, size);
  const rgba = new Uint8Array(temperatureMap.length * 4);
  for (let i = 0; i < temperatureMap.length; i++) {
    const temp = temperatureMap[i];
    const kg = (biomass[i] / 255) * 40;
    const rock = ROCK_COLORS[rockType[i]] ?? SCHIST;
    // A skin of sand or rust tints even bare rock.
    const bare = mix(rock, soilColor(temp, precipitationMap[i], oxygen), 0.35 + 0.55 * ramp(0, 90, soil[i]));
    const ground = mix(bare, plantColor(temp, kg), plantCover(kg));
    for (let c = 0; c < 3; c++) rgba[i * 4 + c] = Math.round(ground[c]);
    rgba[i * 4 + 3] = Math.round(255 * Math.max(snowShare(temp), landIce[i] / 255));
  }
  return rgba;
}
