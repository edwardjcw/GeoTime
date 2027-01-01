// The frontend mirrors several C# enums by number. These tests read the C# source
// so that a value added or moved on one side only is caught.

import enumsSource from '../backend/GeoTime.Core/Models/Enums.cs?raw';
import { describe, it, expect } from 'vitest';
import * as types from '../src/shared/types';
import { getRockColor, getRockName, getSoilName } from '../src/render/cross-section-renderer';
import { soilOrderColor } from '../src/layer-color-mapping';

const source = enumsSource
  .replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '');

function parseCSharpEnum(name: string): Record<string, number> {
  const body = source.match(new RegExp(`enum\\s+${name}\\b[^{]*\\{([^}]*)\\}`))?.[1];
  if (body === undefined) throw new Error(`enum ${name} not found in Enums.cs`);
  const result: Record<string, number> = {};
  let next = 0;
  for (const entry of body.split(',').map((e) => e.trim()).filter(Boolean)) {
    const [key, value] = entry.split('=').map((p) => p.trim());
    if (value !== undefined) next = Number(value);
    result[key] = next++;
  }
  return result;
}

function tsEnum(e: object): Record<string, number> {
  return Object.fromEntries(Object.entries(e).filter(([, v]) => typeof v === 'number'));
}

describe('enums shared with the backend', () => {
  it.each(['RockType', 'SoilOrder', 'CloudGenus', 'DeformationType'] as const)(
    '%s has the same names and values in C# and TypeScript',
    (name) => {
      expect(tsEnum(types[name])).toEqual(parseCSharpEnum(name));
    },
  );

  it('names and colours every rock type', () => {
    for (const value of Object.values(parseCSharpEnum('RockType'))) {
      expect(getRockName(value)).not.toMatch(/^Rock #/);
      expect(getRockColor(value)).not.toBe('#999999');
    }
    expect(getRockName(parseCSharpEnum('RockType').IGN_GRANITE)).toBe('Granite');
  });

  it('names soil orders and gives them the colour shown in the legend', () => {
    const soil = parseCSharpEnum('SoilOrder');
    expect(getSoilName(soil.ENTISOL)).toBe('Entisol');
    expect(soilOrderColor(soil.ENTISOL)).toEqual([200, 180, 140]);
    expect(soilOrderColor(soil.GELISOL)).toEqual([220, 240, 255]);
  });
});
