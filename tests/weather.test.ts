import { describe, expect, it } from 'vitest';
import { airOf, cloudKinds, storms, sunBrightness } from '../src/render/weather';
import { landform, landforms } from '../src/render/landforms';
import { RockType } from '../src/shared/types';
import { bundle } from './state-bundle';

describe('air', () => {
  const today = airOf(0.21, 280e-6, 0.7e-6, 0);

  it('is today\'s air at the present', () => {
    [0.049, 0.115, 0.281].forEach((depth, c) => expect(today.gas[c]).toBeCloseTo(depth, 2));
    expect(today.sun).toBe(1);
    expect(today.seaIron).toBe(0);
  });

  it('is thicker and under a fainter Sun when the planet was young', () => {
    const young = airOf(0, 0.8, 840e-6, -4400);
    expect(young.gas[2]).toBeGreaterThan(1.5 * today.gas[2]);
    expect(young.sun).toBeCloseTo(0.72, 2);
    expect(young.seaIron).toBe(1);
    expect(young.absorbed[2]).toBe(0); // no haze while CO₂ is plentiful
  });

  it('turns orange when methane catches up with carbon dioxide', () => {
    const { absorbed, skylight } = airOf(0, 0.002, 1e-3, -2800);
    expect(absorbed[2]).toBeGreaterThan(5 * absorbed[0]);
    expect(skylight[0] / skylight[2]).toBeGreaterThan(today.skylight[0] / today.skylight[2]);
  });

  it('brightens with the Sun', () => {
    expect(sunBrightness(-4000)).toBeLessThan(sunBrightness(-2000));
  });
});

describe('clouds', () => {
  it('break into heaps where air rises and lie in sheets where it does not', () => {
    const kinds = cloudKinds(bundle(2, { cloudCover: new Uint8Array([200, 200]), cloudType: new Uint8Array([9, 8]) }));
    expect(kinds[0]).toBe(200);
    expect(kinds[1]).toBeGreaterThan(10 * kinds[5]);
  });
});

describe('storms', () => {
  const size = 128;
  const at = (i: number) => 90 - ((Math.floor(i / size) + 0.5) / size) * 180;
  const world = (equator: number) => bundle(size * size, {
    heightMap: new Float32Array(size * size).fill(-3000),
    temperatureMap: Float32Array.from({ length: size * size }, (_, i) => equator - 50 * Math.sin((at(i) * Math.PI) / 180) ** 2),
    cloudCover: new Uint8Array(size * size).fill(150),
  });
  const latitudes = (equator: number) => storms(world(equator), size).filter((s) => s[3] > 0)
    .map((s) => Math.abs((Math.asin(s[1]) * 180) / Math.PI));

  it('form in the middle latitudes, and as cyclones only over warm sea', () => {
    const cool = latitudes(20), warm = latitudes(32);
    expect(cool.length).toBeGreaterThanOrEqual(8);
    expect(cool.every((lat) => lat >= 29 && lat <= 66)).toBe(true);
    expect(warm.filter((lat) => lat < 26).length).toBeGreaterThan(0);
    expect(warm.every((lat) => lat > 6)).toBe(true); // never on the equator
  });

  it('stand in the same places for the same map', () => {
    expect(storms(world(28), size)).toEqual(storms(world(28), size));
  });

  it('do not form without any contrast', () => {
    const even = world(20);
    even.temperatureMap.fill(20);
    expect(storms(even, size).every((s) => s[3] === 0)).toBe(true);
  });
});

describe('landforms', () => {
  const sand = [RockType.SED_SANDSTONE, 1, 0, 0, 28, 50, 5] as const;

  it('stand taller on hard rock', () => {
    const on = (rock: RockType) => landform(rock, 0, 0, 0, 15, 800, 3).rugged;
    expect(on(RockType.IGN_GRANITE)).toBeGreaterThan(2 * on(RockType.SED_SHALE));
  });

  it('are dunes only in dry, bare sand, and largest in the wind', () => {
    expect(landform(...sand).dunes).toBeGreaterThan(0.9);
    for (const [part, value] of [[1, 0], [2, 1], [3, 5], [5, 1500]] as const) {
      const other = [...sand] as [RockType, number, number, number, number, number, number];
      other[part] = value;
      expect(landform(...other).dunes).toBe(0);
    }
    expect(landform(RockType.SED_SANDSTONE, 1, 0, 0, 28, 50, 0).dunes).toBeCloseTo(0.5, 1);
  });

  it('are smooth under ice and soil', () => {
    expect(landform(RockType.IGN_GRANITE, 0, 1, 0, -20, 300, 3)).toMatchObject({ smooth: 0.9, dunes: 0 });
    expect(landform(RockType.IGN_GRANITE, 2, 0, 20, 15, 900, 3).smooth).toBeCloseTo(0.5);
  });

  it('pack into bytes with 128 for average rock', () => {
    expect([...landforms(bundle(1, { rockType: new Uint8Array([RockType.SED_SANDSTONE]) }))]).toEqual([128, 0, 0, 255]);
  });
});
