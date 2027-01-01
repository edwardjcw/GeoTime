import { afterEach, beforeEach, describe, it, expect, vi } from 'vitest';
import { createHubSocket, reconnectDelayMs } from '../src/api/simulation-socket';

class FakeSocket {
  static all: FakeSocket[] = [];
  static get last() { return FakeSocket.all[FakeSocket.all.length - 1]; }
  sent: string[] = [];
  closed = false;
  onopen: (() => void) | null = null;
  onmessage: ((e: { data: string }) => void) | null = null;
  onclose: (() => void) | null = null;
  constructor(readonly url: string) { FakeSocket.all.push(this); }
  send(data: string) { this.sent.push(data); }
  close() { this.closed = true; }
  receive(...records: object[]) {
    this.onmessage?.({ data: records.map((r) => JSON.stringify(r) + '\x1e').join('') });
  }
}

const invocation = (target: string, arg: object) => ({ type: 1, target, arguments: [arg] });

describe('createHubSocket', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    FakeSocket.all = [];
    vi.stubGlobal('WebSocket', FakeSocket);
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('backs off exponentially up to a limit', () => {
    expect([0, 1, 2, 3].map(reconnectDelayMs)).toEqual([1000, 2000, 4000, 8000]);
    expect(reconnectDelayMs(50)).toBe(30_000);
  });

  it('handles messages that arrive together with the handshake response', () => {
    const onConnected = vi.fn();
    const socket = createHubSocket('ws://x', { onConnected });
    socket.connect();
    FakeSocket.last.onopen?.();
    FakeSocket.last.receive({}, invocation('Connected', { seed: 7 }));
    expect(socket.isConnected).toBe(true);
    expect(onConnected).toHaveBeenCalledWith({ seed: 7 });
    socket.disconnect();
  });

  it('reconnects with growing delays, starting over after a success', () => {
    const onDisconnected = vi.fn();
    const socket = createHubSocket('ws://x', { onDisconnected });
    socket.connect();
    FakeSocket.last.onclose?.();
    vi.advanceTimersByTime(1000);
    expect(FakeSocket.all).toHaveLength(2);
    FakeSocket.last.onclose?.();
    vi.advanceTimersByTime(1999);
    expect(FakeSocket.all).toHaveLength(2);
    vi.advanceTimersByTime(1);
    expect(FakeSocket.all).toHaveLength(3);
    expect(onDisconnected).not.toHaveBeenCalled();

    FakeSocket.last.receive({});
    FakeSocket.last.onclose?.();
    expect(onDisconnected).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1000);
    expect(FakeSocket.all).toHaveLength(4);
    socket.disconnect();
  });

  it('stops reconnecting after disconnect()', () => {
    const socket = createHubSocket('ws://x', {});
    socket.connect();
    const first = FakeSocket.last;
    first.onclose?.();
    socket.disconnect();
    vi.advanceTimersByTime(120_000);
    expect(FakeSocket.all).toHaveLength(1);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('answers server traffic with pings so the server keeps the connection', () => {
    const socket = createHubSocket('ws://x', {});
    socket.connect();
    FakeSocket.last.onopen?.();
    FakeSocket.last.receive({});
    vi.advanceTimersByTime(15_000);
    FakeSocket.last.receive({ type: 6 });
    FakeSocket.last.receive({ type: 6 });
    expect(FakeSocket.last.sent.filter((s) => s === '{"type":6}\x1e')).toHaveLength(1);
    socket.disconnect();
  });

  it('replaces a connection the server has gone silent on', () => {
    const socket = createHubSocket('ws://x', {});
    socket.connect();
    const first = FakeSocket.last;
    first.receive({});
    vi.advanceTimersByTime(46_000);
    expect(first.closed).toBe(true);
    expect(FakeSocket.all).toHaveLength(2);
    socket.disconnect();
  });

  it('decodes base64 height maps', () => {
    const onIncrementalStateData = vi.fn();
    const socket = createHubSocket('ws://x', { onIncrementalStateData });
    socket.connect();
    const heights = new Float32Array([1.5, -2]);
    const heightMap = btoa(String.fromCharCode(...new Uint8Array(heights.buffer)));
    FakeSocket.last.receive({}, invocation('IncrementalStateData', { phase: 'surface', heightMap }));
    const event = onIncrementalStateData.mock.calls[0][0];
    expect(event.phase).toBe('surface');
    expect([...new Float32Array(event.heightMap)]).toEqual([1.5, -2]);
    socket.disconnect();
  });
});
