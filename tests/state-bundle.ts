import type { StateBundle } from '../src/api/backend-client';

/** A calm, bare, dry-land state of so many cells under today's air, with the given parts replaced. */
export function bundle(cells: number, parts: Partial<StateBundle> = {}): StateBundle {
  const bytes = (value = 0) => new Uint8Array(cells).fill(value);
  return {
    heightMap: new Float32Array(cells).fill(100), temperatureMap: new Float32Array(cells).fill(15),
    precipitationMap: new Float32Array(cells).fill(800),
    biomass: bytes(), landIce: bytes(), rockType: bytes(), soil: bytes(), cloudCover: bytes(),
    riverFlow: bytes(), riverDirection: bytes(255), lakeDepth: bytes(),
    windU: bytes(128), windV: bytes(128), cloudType: bytes(),
    oxygen: 0.21, carbonDioxide: 280e-6, methane: 0.7e-6, timeMa: 0, pattern: 42,
    ...parts,
  };
}
