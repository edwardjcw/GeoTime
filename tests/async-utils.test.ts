import { afterEach, describe, it, expect, vi } from 'vitest';
import { LatestRequest, StateReplacementQueue, withRetry } from '../src/async-utils';

function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((r) => { resolve = r; });
  return { promise, resolve };
}

describe('LatestRequest', () => {
  it('only accepts the newest request', () => {
    const requests = new LatestRequest();
    const first = requests.begin();
    const observer = requests.observe();
    expect(first() && observer()).toBe(true);
    const second = requests.begin();
    expect([first(), observer(), second()]).toEqual([false, false, true]);
    requests.invalidate();
    expect(second()).toBe(false);
  });
});

describe('withRetry', () => {
  afterEach(() => vi.useRealTimers());

  it('retries until it succeeds', async () => {
    vi.useFakeTimers();
    const fn = vi.fn().mockRejectedValueOnce(new Error('Failed to fetch')).mockResolvedValue('ok');
    const result = withRetry(fn, [100, 200]);
    await vi.advanceTimersByTimeAsync(100);
    await expect(result).resolves.toBe('ok');
    expect(fn).toHaveBeenCalledTimes(2);
  });

  it('rejects with the last error once out of retries', async () => {
    const fn = vi.fn().mockRejectedValue(new Error('down'));
    await expect(withRetry(fn, [0, 0])).rejects.toThrow('down');
    expect(fn).toHaveBeenCalledTimes(3);
  });
});

describe('StateReplacementQueue', () => {
  it('waits for in-flight work, whose results then count as stale', async () => {
    const tick = deferred();
    const onIdle = vi.fn();
    const queue = new StateReplacementQueue(() => tick.promise, onIdle);
    const tickIsCurrent = queue.observe();
    const op = vi.fn(async () => {});

    const done = queue.run(op);
    await Promise.resolve();
    expect(op).not.toHaveBeenCalled();
    expect(queue.busy).toBe(true);
    expect(tickIsCurrent()).toBe(false);

    tick.resolve();
    await done;
    expect(op).toHaveBeenCalledTimes(1);
    expect(queue.busy).toBe(false);
    expect(onIdle).toHaveBeenCalledTimes(1);
  });

  it('skips superseded operations and tells the running one', async () => {
    const gate = deferred();
    const onIdle = vi.fn();
    const queue = new StateReplacementQueue(async () => {}, onIdle);
    let firstStillCurrent = true;
    const first = queue.run(async (isCurrent) => {
      await gate.promise;
      firstStillCurrent = isCurrent();
    });
    await new Promise((r) => setTimeout(r));
    const skipped = vi.fn(async () => {});
    const last = vi.fn(async () => {});
    const rest = [queue.run(skipped), queue.run(last)];
    gate.resolve();
    await Promise.all([first, ...rest]);
    expect(firstStillCurrent).toBe(false);
    expect(skipped).not.toHaveBeenCalled();
    expect(last).toHaveBeenCalledTimes(1);
    expect(onIdle).toHaveBeenCalledTimes(1);
  });

  it('keeps working after an operation throws', async () => {
    const queue = new StateReplacementQueue(async () => {}, () => {});
    await expect(queue.run(async () => { throw new Error('boom'); })).rejects.toThrow('boom');
    const op = vi.fn(async () => {});
    await queue.run(op);
    expect(op).toHaveBeenCalled();
  });
});
