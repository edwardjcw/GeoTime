// ─── Async Helpers ──────────────────────────────────────────────────────────

/**
 * Hands out tokens so that only the response to the most recent request is
 * applied. Starting a new request (or calling `invalidate`) makes every token
 * issued earlier stale.
 */
export class LatestRequest {
  private current = 0;

  /** Start a new request; returns a check that is true while it is the latest. */
  begin(): () => boolean {
    const token = ++this.current;
    return () => token === this.current;
  }

  /** Observe the latest request without superseding it. */
  observe(): () => boolean {
    const token = this.current;
    return () => token === this.current;
  }

  /** Make all outstanding responses stale. */
  invalidate(): void {
    this.current++;
  }
}

/** Run `fn`, retrying after each delay in turn; rejects with the last error. */
export async function withRetry<T>(fn: () => Promise<T>, delaysMs: readonly number[]): Promise<T> {
  for (const delay of delaysMs) {
    try {
      return await fn();
    } catch {
      await new Promise((resolve) => setTimeout(resolve, delay));
    }
  }
  return fn();
}

/**
 * Serialises operations that replace the whole backend state (new planet,
 * restore). A newer operation supersedes older ones: those that have not
 * started are skipped, and the running one sees `isCurrent()` turn false.
 */
export class StateReplacementQueue {
  private epoch = 0;
  private pending = 0;
  private chain: Promise<void> = Promise.resolve();

  /**
   * @param waitForIdle - Resolves once in-flight work against the old state is done.
   * @param onIdle      - Called when the last queued operation has finished.
   */
  constructor(
    private readonly waitForIdle: () => Promise<void>,
    private readonly onIdle: () => void,
  ) {}

  /** True while an operation is queued or running. */
  get busy(): boolean {
    return this.pending > 0;
  }

  /** Returns a check that is true until the state is next replaced. */
  observe(): () => boolean {
    const epoch = this.epoch;
    return () => epoch === this.epoch;
  }

  /** Queue an operation. `op` handles its own errors. */
  run(op: (isCurrent: () => boolean) => Promise<void>): Promise<void> {
    this.epoch++;
    this.pending++;
    const isCurrent = this.observe();
    const result = this.chain
      .then(async () => {
        await this.waitForIdle();
        if (isCurrent()) await op(isCurrent);
      })
      .finally(() => {
        this.pending--;
        if (this.pending === 0) this.onIdle();
      });
    this.chain = result.catch(() => {/* reported to the caller of run() */});
    return result;
  }
}
