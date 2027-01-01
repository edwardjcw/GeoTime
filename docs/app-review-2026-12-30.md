# GeoTime app review, 2026-12-30

Reviewed at commit `60cd4cf`. No product code was changed.

> **Update, 2026-12-31:** these findings have since been fixed in the working tree. Results, and the few items left open, are in [`status.md`](status.md). Line numbers below refer to the reviewed commit.

- **Reproduced**: I ran the code and saw it happen.
- **Read**: found by reading the code; not reproduced.

Timings come from an RTX 2070 that was shared with other work, so treat them as approximate.

## 1. Critical: the simulation does not do what the UI shows

| # | Finding | Status | Where | Suggested fix |
|---|---|---|---|---|
| 1 | **Plates do not move at the default rate.** Each tick rounds displacement to the nearest cell and drops the remainder. 16 ticks of 0.024 Ma changed 0 plate cells; one tick covering the same 0.384 Ma changed 105. | Reproduced | `GpuComputeService.cs:527`, `TectonicEngine.cs:518` | Accumulate rotation per plate; advect only once it reaches a cell |
| 2 | **Climate and vegetation do not run on the 512 grid at the default rate, and existing maps are destroyed.** The coarse engines are rebuilt each tick, so their 1 Ma timer never fires. The unused results are still copied back. Mean wind went 0.638 to 0, and 40 passes cut precipitation detail by about 98%. | Reproduced | `SimulationOrchestrator.cs:461-520` | Keep the coarse engines between ticks; copy back only when they ran; carry soil and cloud data |
| 3 | **No plate is ever continental.** 0 continental plates in all 11 seeds tried (1-10 at grid 64, 7 and 42 at grid 512). A plate counts as oceanic if its mean height is below 0, which a mixed plate always is. Continental collisions, sutures and plate merges therefore never happen. | Reproduced | `PlanetGenerator.cs:320`, `:522` | Classify by crust at the boundary cell, or by continental area fraction |
| 4 | **Convergent and divergent are swapped.** Two plates moving together were labelled DIVERGENT. The GPU version has the same sign. The normal also flips at the antimeridian. | CPU reproduced, GPU read | `BoundaryClassifier.cs:74`, `GpuComputeService.cs:1287` | Swap the sign and wrap longitude, on both paths |
| 5 | **All plates rotate about almost the same axis.** Poles are drawn from -1..1 but used as degrees. | Reproduced | `PlanetGenerator.cs:175`, `TectonicEngine.cs:1572` | Draw poles uniformly over the sphere |
| 6 | **Every logged eruption (intensity > 0.5) lays soot over the whole planet.** Columns averaged 57.7 soot layers out of a 64-layer limit, which pushes out the real geology. The documented 0.9 threshold is not applied. | Reproduced | `EventDepositionEngine.cs:175-220` | Put intensity on the event; apply the threshold |
| 7 | **Event layers stop for good once the log holds 10,000 entries.** Events seen in 10 ticks: 70 before the cap, 0 after. | Reproduced | `SimulationOrchestrator.cs:276`, `:404` | Use a running sequence number, or collect the tick's events directly |
| 8 | **Load State restores only part of the state.** Rock columns, plate list, atmosphere, event log and tick count stay at their later values. After a restore, the layer count was still 232,880 instead of 91,093. | Reproduced | `SimulationOrchestrator.cs:694-886` | Save all engine state; take the advance lock during save and restore |

Fix 3 and 4 together with this one: collision time is added once per boundary cell, not once per tick. A single 0.1 Ma step over 100 cells recorded 10 Ma (`TectonicEngine.cs:1018`), so the 30 Ma merge threshold would be hit almost at once.

## 2. High

| # | Finding | Status | Where |
|---|---|---|---|
| 9 | The north-pole rock column grows without limit: 106,701 km after 120 Ma on a 128 grid. Likely cause: whole columns are appended to that one cell on every remap. | Reproduced | `StratigraphyStack.cs:149` |
| 10 | The LLM settings panel cannot save. The client sends POST and the server only accepts PUT, giving a 405. The E2E test skips its assertion when no PUT arrives, so it passes anyway. | Reproduced (405) | `backend-client.ts:619`, `Program.cs:646` |
| 11 | OpenAI fails with the shipped config: `BaseUrl` is `""`, and `??` does not replace an empty string. LlamaSharp setup has the same problem with `ModelUrl` and `ModelPath`. | Request error reproduced, LlamaSharp read | `OpenAiProvider.cs:46`, `LocalLlmSetupService.cs:254` |
| 12 | LLM setup progress is sent as `PercentTotal` but the client reads `percentTotal`, so the panel gets undefined values. | Casing reproduced, UI read | `Program.cs:690` |
| 13 | Saving a provider replaces its whole config, so changing the model erases the API key. | Read | `LlmSettingsService.cs:58` |
| 14 | Any website can call the local API, including `POST /api/llm/setup/...`, which downloads and runs an installer with no signature check. CORS allows every origin. | CORS reproduced, rest read | `Program.cs:24`, `LocalLlmSetupService.cs` |
| 15 | Resuming after a pause simulates the whole pause in one uncapped step. | Read | `main.ts:1480` |
| 16 | Drainage area is computed in slope order, not height order, so large rivers are undercounted (20 became 5, 19 became 4). | Reproduced | `ErosionEngine.cs:126` |
| 17 | Extinct features gain a history entry on every detection, so save size grew from 1.5 MB to 6.5 MB over 375 ticks on a 64 grid. | Reproduced | `FeatureEvolutionTracker.cs:367` |
| 18 | Oxygen and CO2 changes depend on grid size. After 10 Ma, CO2 was 3.6e-4 at grid 32 and had hit its floor at grid 128. | Reproduced | `BiomatterEngine.cs:62` |
| 19 | An engine exception escapes the `catch (AggregateException)` and aborts the tick after the clock has moved. | Pattern reproduced | `SimulationOrchestrator.cs:451`, `:501` |
| 20 | At 1280x720 the timeline covers the last sidebar button, so "event layers" cannot be clicked. | Reproduced (E2E) | `app-shell.ts:750`, `:966` |
| 21 | Generating a planet while a tick is running can throw, because `GeneratePlanet` does not take the advance lock. One failure in 239 generations at grid 64; the likely cause of an E2E failure at grid 512, where `/advance` failed during "new planet". | Reproduced (rare) | `SimulationOrchestrator.cs:116` |

## 3. Medium and low

All read, not reproduced, unless marked.

- Rock and soil names in the inspector do not match the backend: granite shows as "Limestone", Entisol as "Alfisols" (`main.ts:384-394`). `shared/types.ts` already has the right order.
- Crust thickness in cross-sections is divided by 1000 although it is already in km (`CrossSectionEngine.cs:83`).
- The water sphere has only 32x16 segments, so its facets sink below sea level and shallow sea floor shows through (`globe-renderer.ts:408`).
- The event-layer overlay keeps using a disposed height texture after each height update (`globe-renderer.ts`, `updateHeightMap`).
- Closing the weather layer can leave the simulation stopped if a request was in flight when it opened (`main.ts:771`).
- Load State does not refresh plates, overlays or the inspector.
- The WebSocket never reconnects.
- The convergence rate uses degrees/Ma as though it were radians/year (`GeologicalContextAssembler.cs:214`).
- Feature IDs follow scan order, so names can jump between features. Centroids are wrong for features crossing the antimeridian.
- `EventLog` is an unlocked list, written by parallel engines and read by API threads.
- `ollama pull` output on stderr is redirected but not read until exit, so setup can hang.
- A resumed model download corrupts the file if the server ignores the range request.
- The Unreal client expects heights from -1 to 1, but the API sends metres.
- Rock ages mix positive ages with negative timestamps. (Reproduced: 806 negative and 15,578 positive cells.)
- `deltaMa` has no upper limit or NaN check.
- Up to 500 snapshots of about 15 MB each are kept in memory.

## 4. Optimizations, by likely gain

1. **Event deposition**: 11-13 s of a 12-18 s tick at 1 Ma per tick. Fixing finding 6 removes most of it. Until then, rates near 1 Ma/s fall behind, and each longer tick makes the next step larger.
2. **Rock-column remapping**: 435 of 474 ms of plate advection at the default rate, spent cloning every layer although nothing moved. The fix for finding 1 avoids it on most ticks; also move lists rather than clone them.
3. **Cap `deltaMa` per request** so a slow tick cannot snowball.
4. **Do not await height pushes inside a tick.** About 1 MB is sent twice per tick, so a slow client stalls the simulation. This also skews the per-phase timings.
5. **Use the binary endpoints** that already exist, instead of JSON arrays for 262,144-cell maps.
6. **Cache boundaries for the inspector**, and avoid copying every column for the event-layer map.

## 5. Tests, CI and dependencies

- **CI has been failing on `main`** at the backend test step, so the frontend build, frontend tests and E2E never run there.
- **Backend: 63 of 466 failed locally** (two tests with side effects left out; a full first run had 59 of 468). 61 are one bug: the performance log name uses second precision, so two hosts started in the same second collide (`SessionPerformanceLogger.cs:36`). Add a GUID to the name.
- The other two: `session_end` is never written because `Dispose` sets `_disposed` first (`SessionPerformanceLogger.cs:79`), and a timing test expects a log entry that was not written in this run.
- **Tests change the developer's machine.** One rewrites the real `%APPDATA%\GeoTime\llm-settings.json`; another starts a real `ollama serve` that outlives the run and can hang `dotnet test` when its output is piped.
- **Frontend**: 462 of 462 pass. 24 of the 35 test files import the TypeScript simulation copies in `src/geo`, `src/proc` and `src/kernel`, which the app does not run; it uses the C# engines.
- **E2E**: 107 of 112 pass. Three failures are the covered "event layers" button (finding 20), one is probably the race in finding 21, and one is a failed provider-list request during the wind test whose cause is not established. Run as two parallel copies with separate ports.
- **npm audit**: 9 vulnerabilities (1 critical, 5 high, 3 moderate), all marked fixable.
- README test counts and the "16-bit" heightmap note are out of date.

## 6. Suggested order

1. Tests and CI (section 5), so later fixes are checked.
2. Findings 6 and 7, then 1 and 2: the largest speed gain, and the world starts to change.
3. Findings 3, 4, 5 and the collision timer together, since each hides the others. Expect terrain to change and some tests to need new values.
4. Save/load (8), then LLM settings and CORS (10-14).
