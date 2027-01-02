# Plan: a planet that looks true to life

Status, 2027-01-02: R0 to R7 are implemented, and so is the follow-up on their main limits ("Deep Time" in the status file). Results and shortfalls are in [`status.md`](status.md).

![Before, after R1 and after R2](images/visual-realism-r0-r2.png)

Goal: from orbit, the planet should pass for a photograph of a real Earth-like world, and its shape should come from the simulation rather than from decoration painted on top.

## 1. What is wrong today

Measured on commit `2905326`, 512 grid, CPU. Seed 42 was run from 4.5 to 2.5 Ga ago with the default plate onset (3.8 Ga); seed 7 for 400 Ma with plates active from the start. Nothing later than 2.4 Ga ago was examined. Earth figures are approximate textbook values.

| Measure | GeoTime | Earth |
|---|---|---|
| Surface between 0 and 1 km above sea level | 0.01-0.3% early, 2.5% at 2.5 Ga ago | about 21% |
| Continental shelf (0 to -200 m) | 0-0.15% | about 5% or more |
| Median height of land cells on the coast | +1,190 to +1,670 m | near 0 |
| Median height of sea cells on the coast | -3,700 to -3,770 m | near 0 |
| Ocean floor | one flat level near -3,727 m | -2,600 m at ridges to about -6,000 m |

The typical coast is a cliff about 5 km high.

**What already works:** after about 1.3 billion years of plate motion, the height data has irregular continents and believable mountain belts up to 7.7 km. The renderer hides most of this, which is why R1 comes early.

Causes, roughly in order of how much they hurt the picture:

| # | What you see | Cause | Where |
|---|---|---|---|
| 1 | Continents are diamonds when plates start; collisions and rifts only break this up over hundreds of Ma | They grow by 4-neighbour flood fill, whose natural shape is a diamond | `PlanetGenerator.GrowContinentalDomain` |
| 2 | Flat plateau continents, cliff coasts, no shelves | Crust is either 7 km or 35 km, with nothing between. Spreading acts only above 40 km, so the edge never softens | `PlanetGenerator.ClassifyPlatesAndCrust`, `ApplyPlateTectonicsOnsetTransition`; `TectonicEngine.SpreadThickCrust` |
| 3 | Erosion leaves no lasting mark | Erosion and deposition change height but not crust thickness, so isostasy restores the old height within tens of Ma | `ErosionEngine`, `GlacialEngine`, `WeatheringEngine`, `TectonicEngine.ApplyIsostasy` |
| 4 | Sea floor is flat apart from cell-wide ripples and trenches | Ocean depth depends on crust thickness only, not on age. The ripples look like leftovers of whole-cell plate motion (not confirmed) | `TectonicEngine.EquilibriumHeight`, `GAP_FLOOR_HEIGHT` |
| 5 | Coastlines follow mesh triangles | Colour uses height interpolated between vertices about 220 km apart, while grid cells are at most 78 km | `globe-renderer.ts`, `vHeight`, `SUBDIVISION_LEVEL` |
| 6 | Mountains and valleys are not shaded | Lighting uses the smooth sphere's normal | `globe-renderer.ts`, `vNormal` |
| 7 | Blocky, bright green land | Hard-edged biome table in saturated colours, drawn from a climate grid of 128 cells | `biomeColor`, `updateBiomeBaseMap` |
| 8 | Green land 4.5 billion years ago | Land colour and plant growth ignore the age of the planet | `biomeColor`, `VegetationEngine` |
| 9 | Plastic ocean, no air, no clouds, black sky at ground level | Plain Phong water; no atmosphere or cloud layer. Cloud cover is simulated but never sent to the client | `globe-renderer.ts`, `Program.cs` |
| 10 | Lumpy outline | Heights are drawn about 32 times too tall, which turns cliff coasts into steps on the horizon | `DISPLACEMENT_SCALE` |

## 2. Approach

- **Fix the shape in the simulation, the look in the renderer.** Painting shelves or mountains on in a shader would disagree with the inspector, cross-sections and Unreal.
- **Keep 0 m as sea level.** Many engines test `h < 0`. Where sea level should move, shift the isostatic datum instead.
- **One visible step per phase**, each with before and after images from the same seeds, ages and camera positions.

## 3. Phases

### R0. Baseline and measuring tools

- Backend test helper that reports, weighted by true cell area: land share, share per 1 km height band, shelf share, coastal heights, and coastline shape.
- Capture script that saves images at fixed seeds (42, 7 and one more), ages (4.5, 3.5, 2.0, 0.5 and 0 Ga ago) and cameras (orbit, limb, close, night side).

Done when: one command reproduces the table above and the image set.

### R1. Renderer: draw the terrain that already exists

Files: `src/render/globe-renderer.ts`, new `src/render/shaders/`.

- Read height per pixel, with smooth (bicubic) filtering, so coasts follow the data rather than the mesh.
- Compute the surface normal per pixel from the height map, allowing for cell width by latitude and for the poles.
- Work in linear colour, with filmic tone mapping and sRGB output. Data overlays keep their exact legend colours.
- Reduce height exaggeration once R2 lands, and give relief shading its own strength setting. First-person mode uses the same scale constant, so change them together.

Done when: no straight triangle edges on any coast; mountain ranges show lit and shaded sides; overlay colours still match their legends.

### R2. Continents with natural shapes and real margins

Files: `PlanetGenerator.cs`, `TectonicEngine.cs`, `PlateAdvector.cs`.

- Replace the flood fill with growth in order of great-circle distance plus multi-octave noise. This gives irregular coasts, bays and islands with no grid direction. Keep the existing rules on plate interiors and target area.
- Also perturb plate borders with noise, so they are not straight lines.
- Give crust a thickness profile: thick old cores, 30-35 km interiors, then thinning to 7 km across a margin of a few hundred km. Shelves and slopes then follow from isostasy.
- Vary interior thickness gently so continents have basins and uplands.
- Thin the margin when a continent rifts, so new coasts get shelves too.
- Check every use of `IsContinental`, which is a thickness threshold: thinned margins must still collide, suture and advect as continental crust.

Done when, on three seeds just after generation and after 500 Ma: 12% or more of the surface lies at 0-1 km, shelves cover 3-8%, median coastal land is below 300 m, and no continent is a diamond in the image set.

### R3. Relief that lasts, and an ocean floor with age

Files: `ErosionEngine.cs`, `GlacialEngine.cs`, `WeatheringEngine.cs`, `TectonicEngine.cs`, `GpuComputeService.cs`.

- Erosion removes crust and deposition adds it. Old ranges then wear down and stay down, and deltas and shelves build out.
- Route rivers in 8 directions using true distances, and carry water through pits to an outlet.
- Ocean depth follows age: about 2,600 m at a ridge, deepening with the square root of age and levelling off near 5,500-6,000 m. `RockAgeMap` already holds the age.
- Find the cause of the cell-wide ripples on the sea floor and remove them.
- Conserve ocean volume by adjusting the isostatic datum slowly, so land share stays plausible over the full history.
- Widen collision uplift from single boundary cells into belts, with foothills and plateaus. Tune volcanic arcs and trenches to match.
- Apply the same isostasy rule on CPU and GPU.

Done when: ridges, abyssal plains and trenches can be seen in the topo overlay; a range with no active collision loses most of its height over about 200 Ma; land stays at 22-38% through full histories on three seeds; rock budgets balance.

### R4. Land colours that follow climate, life and time

Files: `globe-renderer.ts`, `Program.cs`, `backend-client.ts`, `VegetationEngine.cs`.

- Extend the state bundle with biomass, ice thickness, cloud cover and river flow as one byte per cell: about 1 MB on top of today's 3 MB.
- Blend muted, satellite-like colours continuously over temperature and rainfall, with no hard classes. Green comes from simulated biomass; bare ground takes its colour from rock and soil.
- Draw snow, land ice and sea ice from simulated ice and temperature, with soft edges.
- Add eras: dark volcanic rock and a hazy sky first, then bare rock in browns and reds once oxygen rises, and green land only once the simulated air holds enough oxygen for roots (changed from a fixed date, 470 Ma ago, which is Earth's own history). Check the knock-on effects on climate and oxygen.
- Interpolate climate smoothly from the 128 grid and apply cooling with height at full resolution, so snow lines follow mountains.

Done when: no visible blocks or class edges; the 4.5 Ga image has no green; deserts, forests and ice sit where the overlays say they should.

### R5. Ocean, atmosphere and clouds

Files: new `src/render/sky.ts`, `src/render/shaders/atmosphere.ts` and `src/render/shaders/clouds.ts`, plus `globe-renderer.ts`.

- Ocean: colour from depth (turquoise shelves to dark blue basins), a tight sun glint with wave detail, and a brighter edge at grazing angles.
- Atmosphere: blue rim, soft day-night boundary with warm colours, haze towards the horizon, and a real sky in first-person mode.
- Clouds: a separate shell driven by simulated cloud cover, with procedural swirls stretched along the wind and soft shadows on the surface. Include an on/off switch, and hide clouds while a data overlay is showing.
- Faint star background.

Done when: limb, night-side and ground-level images look natural; overlays stay readable.

### R6. Detail when you zoom in

- Add fine terrain detail between grid cells, based on local slope, height and rock type and fixed by seed. It is for display only: inspector and cross-section values do not change.
- Use a finer mesh near the camera and a coarse one far away.
- Draw large rivers and lakes from simulated flow.

Done when: zooming from orbit to the ground never shows flat facets, blurry blocks or popping.

### R7. Close-out

- Bring Unreal to the same look where its data allows, or record the gap in `docs/status.md`.
- Update the README, `docs/status.md` and the E2E screenshots.

## 4. Order and dependencies

R0 first. R1 and R2 touch different code and can be done side by side. R3 needs R2. R4 and R5 need R1. R6 needs R3 and R5. R7 last.

The biggest change for the least work is **R0 + R1 + R2**: natural continents, proper coasts and shaded mountains.

## 5. Checks for every phase

- xUnit tests for backend changes, Vitest for client changes, Playwright for anything visible.
- Before and after images from the R0 script, looked at by a person.
- Same seed gives the same history twice, and save and restore still continue identically.
- Backend tick time stays within 20% of today's 150 ms per 1 Ma at 512. The renderer holds 60 FPS at 1080p on the RTX 2070, with a lower-quality setting for weaker machines and for the software renderer used in CI.

## 6. Risks

| Risk | Handling |
|---|---|
| Existing seeds will produce different planets, and many backend tests involve heights | Expected. Change a test value only after confirming that the new behaviour is right |
| Land share drifts over billions of years once erosion is permanent | Ocean volume rule in R3, plus full-history runs on three seeds |
| Thinned margins are mistaken for ocean crust | Audit `IsContinental` in R2, with tests for collision and suturing at margins |
| Feature detection treats 1,500 m as a mountain | Revisit the threshold once continents are mostly below 1 km |
| Old saved snapshots lack new fields | Bump the snapshot format. Snapshots live only in memory, so no migration is needed |
| Shaders too slow on integrated graphics | Quality setting, measured in R1, R5 and R6 |

## 7. Decisions for you

1. **Early Earth**: this plan makes the young planet bare rock and haze instead of green. That is true to life, but the first view of a new planet will be less inviting.
2. **Height exaggeration**: true scale would make mountains invisible in outline. The plan reduces it from about 32 times to roughly 5-8 times and lets shading show the relief.
3. **Clouds on by default**: more lifelike, but they hide some land. The plan turns them on, with a switch.
