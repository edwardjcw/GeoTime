// Tests for the REST client: MessagePack maps, their JSON fallback, and LLM writes.

import { afterEach, describe, it, expect, vi } from 'vitest';
import { getHeightMap, getPlateMap, getStateBundle, setLlmActive } from '../src/api/backend-client';
import { decodeNumberArray } from '../src/api/msgpack';

const bytes = (...b: number[]) => new Uint8Array(b).buffer;
const floats = (n: number) => new Float32Array(n);

function packFloats(values: number[]): ArrayBuffer {
  const view = new DataView(new ArrayBuffer(5 + values.length * 5));
  view.setUint8(0, 0xdd);
  view.setUint32(1, values.length);
  values.forEach((v, i) => {
    view.setUint8(5 + i * 5, 0xca);
    view.setFloat32(6 + i * 5, v);
  });
  return view.buffer;
}

function mockFetch(respond: (url: string, init?: RequestInit) => Response) {
  const mock = vi.fn(async (url: string, init?: RequestInit) => respond(url, init));
  vi.stubGlobal('fetch', mock);
  return mock;
}

afterEach(() => vi.unstubAllGlobals());

describe('decodeNumberArray', () => {
  it('decodes float arrays', () => {
    expect([...decodeNumberArray(packFloats([1.5, -4000, 0]), floats)]).toEqual([1.5, -4000, 0]);
  });

  it('decodes every integer width', () => {
    const buf = bytes(0x97, 0x05, 0xcc, 200, 0xcd, 0x01, 0x00, 0xce, 0, 1, 0, 0, 0xff, 0xd0, 0x80, 0xd1, 0xff, 0x00);
    expect([...decodeNumberArray(buf, floats)]).toEqual([5, 200, 256, 65536, -1, -128, -256]);
  });

  it('rejects anything that is not a complete number array', () => {
    expect(() => decodeNumberArray(bytes(0x81, 0x01, 0x02), floats)).toThrow(/expected an array/);
    expect(() => decodeNumberArray(bytes(0xdd, 0xff, 0xff, 0xff, 0xff), floats)).toThrow(/truncated/);
    expect(() => decodeNumberArray(bytes(0x91, 0xc0), floats)).toThrow(/unsupported/);
    expect(() => decodeNumberArray(bytes(0x91, 0x01, 0x01), floats)).toThrow(/trailing/);
  });
});

describe('map fetching', () => {
  it('uses only the binary endpoint when it works', async () => {
    const mock = mockFetch(() => new Response(packFloats([10, -20])));
    expect([...await getHeightMap()]).toEqual([10, -20]);
    expect(mock).toHaveBeenCalledTimes(1);
    expect(mock.mock.calls[0][0]).toMatch(/\/api\/state\/heightmap\/binary$/);
  });

  it('falls back to JSON when the binary endpoint is missing', async () => {
    mockFetch((url) => url.endsWith('/binary')
      ? new Response('not found', { status: 404 })
      : Response.json([1, 2, 65535]));
    const map = await getPlateMap();
    expect(map).toBeInstanceOf(Uint16Array);
    expect([...map]).toEqual([1, 2, 65535]);
  });

  it('does not fall back after an abort', async () => {
    const controller = new AbortController();
    controller.abort();
    const mock = mockFetch(() => { throw new DOMException('aborted', 'AbortError'); });
    await expect(getHeightMap(controller.signal)).rejects.toThrow('aborted');
    expect(mock).toHaveBeenCalledTimes(1);
  });

  it('rejects a state bundle of the wrong size', async () => {
    mockFetch(() => new Response(new ArrayBuffer(12)));
    await expect(getStateBundle(4)).rejects.toThrow(/expected 112/);
  });

  it('decodes every part of a state bundle', async () => {
    const buf = new ArrayBuffer(112);
    new Float32Array(buf, 0, 12).set([1, 2, 3, 4, 10, 20, 30, 40, 100, 200, 300, 400]);
    new Uint8Array(buf, 48, 44).set([...Array(44).keys()]);
    new Float32Array(buf, 92, 5).set([0.25, 0.5, 0.125, -2500, 42]);
    mockFetch(() => new Response(buf));
    const bundle = await getStateBundle(4);
    expect([...bundle.temperatureMap]).toEqual([10, 20, 30, 40]);
    expect([...bundle.biomass, ...bundle.landIce]).toEqual([0, 1, 2, 3, 4, 5, 6, 7]);
    expect([...bundle.rockType, ...bundle.soil]).toEqual([8, 9, 10, 11, 12, 13, 14, 15]);
    expect([...bundle.cloudCover]).toEqual([16, 17, 18, 19]);
    expect([...bundle.riverFlow, ...bundle.riverDirection]).toEqual([20, 21, 22, 23, 24, 25, 26, 27]);
    expect([...bundle.lakeDepth]).toEqual([28, 29, 30, 31]);
    expect([...bundle.windU, ...bundle.windV]).toEqual([32, 33, 34, 35, 36, 37, 38, 39]);
    expect([...bundle.cloudType]).toEqual([40, 41, 42, 43]);
    expect(bundle).toMatchObject({ oxygen: 0.25, carbonDioxide: 0.5, methane: 0.125, timeMa: -2500, pattern: 42 });
  });
});

describe('setLlmActive', () => {
  it('sends a PUT, the only method the endpoint accepts', async () => {
    const mock = mockFetch(() => Response.json({ provider: 'Template' }));
    await setLlmActive('Template', { model: 'm' });
    const [url, init] = mock.mock.calls[0];
    expect(url).toMatch(/\/api\/llm\/active$/);
    expect(init?.method).toBe('PUT');
    expect(JSON.parse(init?.body as string)).toEqual({ provider: 'Template', settings: { model: 'm' } });
  });
});
