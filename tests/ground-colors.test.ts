import { describe, it, expect } from 'vitest';
import { groundColors } from '../src/render/ground-colors';
import { RockType } from '../src/shared/types';

interface Place { temp: number; rain: number; kg?: number; rock?: RockType; soil?: number; ice?: number; oxygen?: number }

/** Colour of one place. */
function look({ temp, rain, kg = 0, rock = RockType.IGN_GRANITE, soil = 255, ice = 0, oxygen = 0.2 }: Place) {
  const [r, g, b, snow] = groundColors({
    heightMap: new Float32Array([100]),
    temperatureMap: new Float32Array([temp]), precipitationMap: new Float32Array([rain]),
    biomass: new Uint8Array([(kg / 40) * 255]), landIce: new Uint8Array([ice]),
    rockType: new Uint8Array([rock]), soil: new Uint8Array([soil]), cloudCover: new Uint8Array(1),
    riverFlow: new Uint8Array(1), riverDirection: new Uint8Array(1).fill(255), lakeDepth: new Uint8Array(1), oxygen,
  }, 1);
  return { r, g, b, snow };
}

describe('groundColors', () => {
  it('shows green only where plants grow', () => {
    for (let temp = -30; temp <= 40; temp += 5) {
      for (let rain = 0; rain <= 3000; rain += 250) {
        for (const oxygen of [1e-6, 0.2]) {
          const { r, g } = look({ temp, rain, oxygen });
          expect(g).toBeLessThanOrEqual(r);
        }
      }
    }
    const forest = look({ temp: 26, rain: 2500, kg: 38 });
    expect(forest.g).toBeGreaterThan(forest.r + 15);
    expect(forest.g).toBeGreaterThan(forest.b + 15);
  });

  it('turns soil from grey to rust once the air holds oxygen', () => {
    const redness = (oxygen: number) => {
      const { r, b } = look({ temp: 26, rain: 1500, oxygen });
      return r - b;
    };
    expect(redness(1e-6)).toBeLessThan(25);
    expect(redness(0.02)).toBeGreaterThan(60);
  });

  it('shows dark lava, pale desert and white ice', () => {
    const sum = (p: Place) => { const { r, g, b } = look(p); return r + g + b; };
    expect(sum({ temp: 10, rain: 400, rock: RockType.IGN_BASALT, soil: 0 }))
      .toBeLessThan(sum({ temp: 10, rain: 400, soil: 0 }));
    expect(sum({ temp: 28, rain: 40 })).toBeGreaterThan(450);
    expect(look({ temp: -12, rain: 300 }).snow).toBe(255);
    expect(look({ temp: 5, rain: 300 }).snow).toBe(0);
    expect(look({ temp: 5, rain: 300, ice: 255 }).snow).toBe(255);
  });

  it('carries the land colour two cells out to sea', () => {
    const size = 8;
    const n = size * size;
    const land = (i: number) => i % size < 3;
    const bytes = (value: (i: number) => number) => Uint8Array.from({ length: n }, (_, i) => value(i));
    const rgba = groundColors({
      heightMap: Float32Array.from({ length: n }, (_, i) => (land(i) ? 100 : -100)),
      temperatureMap: new Float32Array(n).fill(25), precipitationMap: new Float32Array(n).fill(2000),
      biomass: bytes((i) => (land(i) ? 240 : 0)), soil: bytes((i) => (land(i) ? 200 : 0)),
      landIce: bytes(() => 0), rockType: bytes((i) => (land(i) ? RockType.IGN_GRANITE : RockType.IGN_BASALT)), cloudCover: bytes(() => 0),
      riverFlow: bytes(() => 0), riverDirection: bytes(() => 255), lakeDepth: bytes(() => 0), oxygen: 0.2,
    }, size);
    const cell = (col: number) => [...rgba.slice((3 * size + col) * 4, (3 * size + col) * 4 + 4)];
    for (const col of [3, 4, 6, 7]) expect(cell(col)).toEqual(cell(1));
    expect(cell(5)).not.toEqual(cell(1));
  });

  it('changes gradually with climate, without class borders', () => {
    for (let temp = -25; temp < 35; temp += 0.5) {
      const a = look({ temp, rain: 600, kg: 5 });
      const b = look({ temp: temp + 0.5, rain: 600, kg: 5 });
      for (const c of ['r', 'g', 'b'] as const) expect(Math.abs(a[c] - b[c])).toBeLessThan(9);
      expect(Math.abs(a.snow - b.snow)).toBeLessThan(25);
    }
  });
});
