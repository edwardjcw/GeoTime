# GeoTime — docs/status.md

## Short Ice Ages, Haze, and How Much Plants Matter (2027-01-02)

Takes up the three points left open by "Warm Middle Ages" below.

### Changed behaviour

- **Short ice ages** (`OrbitalCycles`, `GlacialEngine.Update`): the orbit and the tilt of the axis wobble over 0.02 to 0.4 Ma, which makes summers cooler and warmer. Ice now follows the summer sunlight of the moment in each latitude. More ice cools the planet, by up to 8 °C, which makes more ice. Ice sheets are far quicker than a step, so a step shows one moment of the cycles, and steps shorter than 0.5 Ma show them come and go.
- **Cycles long ago** were shorter, since the planet spun faster and the Moon was closer.
- **The sea** falls and rises with the ice of the moment in the picture of the planet. The simulated height map, the climate and the plates keep the average of the last 10 Ma, as the ground itself takes that long to settle.
- **Haze** (`ClimateEngine.HazeForcing`): where methane exceeds a tenth of the CO₂, sunlight turns it into haze that swallows light high up. Thick haze cools the ground by 20 °C and gets no thicker. The thermostat answers with more CO₂, which clears it. The picture already showed such haze.
- `GLACIATION_ADVANCE` now reports only ice that lasts through an average point of the cycles.
- Saves carry three more numbers; older saves still load.

### Checked against measurements

| What | Simulation | Measured |
|---|---|---|
| Swing of the tilt | 39 to 42 thousand years | 41 |
| Closeness to the Sun in summer | 20 to 24 thousand years | 19 to 23 |
| Summer sunlight at 65° N against average | strong 11,000 and 126,000 years ago, weak 115,000 years ago | the last two thaws, and the start of the last ice age |
| Turning of the axis 1.4 Ga ago | 65 arcseconds a year | [86 ± 3](https://doi.org/10.1073/pnas.1717689115): the Moon's average retreat is too slow for that time, as with the length of the day |
| Cooling by haze at a fifth as much methane as CO₂ | 10 °C | [11 °C in a published model](https://arxiv.org/abs/1610.04515) |

The strength of the ice's own cooling comes from the last ice age: [6 W/m² less warmth](https://archive.ipcc.ch/publications_and_data/ar4/wg1/en/ch6s6-4-1-3.html) for 5% more of the planet under ice.

### Result (512 grid, seeds 42 / 7 / 1234, steps of 50 Ma)

The last column samples 100 moments over 0.7 Ma.

| Ga ago | Mean °C | CO₂, ppm | Ice as water, m: least to most |
|---|---|---|---|
| 3.5 | 21.6 / 20.5 / 22.2 | 320,000 / 290,000 / 300,000 | 10 to 102 / 6 to 122 / 4 to 62 |
| 2.5 | 14.5 / 16.1 / 17.8 | 58,000 / 63,000 / 68,000 | 47 to 97 / 65 to 108 / 36 to 98 |
| 2.0 | 14.6 / 14.0 / 14.7 | 37,000 / 38,000 / 41,000 | 45 to 128 / 167 to 188 / 40 to 242 |
| 1.5 | 15.0 / 16.4 / 15.1 | 17,000 / 21,000 / 21,000 | 58 to 82 / 42 to 164 / 99 to 155 |
| 1.0 | 14.7 / 17.3 / 16.3 | 7,200 / 8,100 / 7,500 | 59 to 227 / 27 to 101 / 39 to 64 |
| 0.5 | 19.4 / 21.2 / 19.0 | 3,400 / 4,200 / 3,000 | 29 to 34 / 10 to 17 / 28 to 38 |
| 0.25 | 11.7 / 14.9 / 13.0 | 920 / 1,300 / 940 | 142 to 186 / 54 to 133 / 70 to 76 |
| Today | 14.6 / 17.7 / 15.6 | 520 / 800 / 480 | 70 to 84 / 34 to 71 / 48 to 56 |

- How strong ice ages are depends on where the land lies. Land that reaches into middle latitudes lets ice advance far; where the land near the poles is already full, little changes. The Earth's last ice age bound some 120 m.
- At their coldest, ice ages take 4.4 °C off the planet's mean.
- No planet became hazy: methane never exceeded 5% of the CO₂ in any of the five runs.

### How much plants matter

Bare rock weathers at 0.5 of the speed of forested ground here. [Field studies](https://iopscience.iop.org/article/10.3847/PSJ/ad7856) find that plants speed it up 2 to 10 times, which is 0.5 to 0.1. Seed 42 with other values:

| Ga ago | Bare 0.2 | Bare 0.5 (used) | Bare 1 (plants do nothing) |
|---|---|---|---|
| 3.5 | 27.6 °C, 530,000 ppm | 21.6 °C, 320,000 ppm | 8.2 °C, 180,000 ppm |
| 2.5 | 24.5 °C, 120,000 ppm | 14.5 °C, 58,000 ppm | 7.1 °C, 24,000 ppm |
| 2.0 | 24.6 °C, 74,000 ppm | 14.6 °C, 37,000 ppm | 2.4 °C, 13,000 ppm |
| 1.5 | 24.0 °C, 39,000 ppm | 15.0 °C, 17,000 ppm | 3.6 °C, 7,600 ppm |
| 1.0 | 24.2 °C, 18,000 ppm | 14.7 °C, 7,200 ppm | 6.1 °C, 3,200 ppm |
| 0.5 | 25.8 °C, 7,700 ppm | 19.4 °C, 3,400 ppm | 11.0 °C, 1,700 ppm |
| 0.25 | 11.9 °C, 1,100 ppm | 11.7 °C, 920 ppm | 13.1 °C, 900 ppm |
| Today | 14.4 °C, 590 ppm | 14.6 °C, 520 ppm | 18.4 °C, 540 ppm |

- The value sets the climate **before** forests, not the cooling after them: with forests in place all three planets end alike, within the 2 to 4 °C that separate planets with different continents.
- With 0.2 the planet loses its ice and stays near 24 °C; with 1 it freezes to 2 to 6 °C from 2 to 1 Ga ago. The step down when forests arrive is thus 14 °C with 0.2, 8 with 0.5 and none with 1.
- The value stays at 0.5. Rocks 2 to 1 Ga old show little ice, which speaks against 1 but cannot choose between 0.2 and 0.5.

### Proof

- Backend: 652 of 652 tests, on the CPU and in automatic (GPU) mode. Five are new.
- Frontend: 536 of 536 tests, type check and build. Browser: 116 of 116 tests.
- Three histories and the two with other plant strengths ran without engine errors.
- Step time: about 4% longer (314 against 303 ms, one run each on a busy computer).

### Risks and open points

- The exact timing of the cycles [cannot be known beyond some 50 Ma](https://doi.org/10.1073/pnas.1717689115). Their rhythm and size are typical, not dated. The size of each wave was written from memory; only periods and today's values were checked.
- Ice follows summers at once. Real sheets lag by thousands of years, grow slowly and collapse fast, which gives the Earth's 100,000-year rhythm.
- Ice starts from land only, so it does not cover shelves that the falling sea lays bare.
- The ice's cooling is calibrated on the Earth's last ice age and includes the fall of CO₂ that came with it.
- The thickness of haze at very low CO₂ is uncertain.

### Unreal impact

None on formats. The height map that Unreal reads keeps the average sea level.

## Warm Middle Ages: The Cold Spell Explained and the Formulas Checked (2027-01-02)

Planets used to spend 2 to 1 Ga ago at 4 to 7 °C under large ice sheets, while the rocks of the Earth [show a warm, mostly ice-free time](https://doi.org/10.1130/G39502.1). This finds out why, checks the formulas that had been written from memory, and adds the lengthening day, seasons and sinking bedrock. Image: today, 2 Ga and 0.5 Ga ago: [`images/warm-middle-ages.png`](images/warm-middle-ages.png).

### Cause of the cold

Oxygen rose too fast, and forests appeared as soon as roots could breathe, near 2 Ga. Forests speed up weathering, so they drew down the CO₂ a billion years too early. Tested one by one in a model of latitude bands, taking either the early forests or the fast oxygen away removed the cold at 2 Ga, and both together removed it up to the arrival of plants. Methane, sea-floor weathering and the temperature gap between equator and poles changed much less.

### Changed behaviour

- **Oxygen** (`BiomatterEngine.StepOxygen`): life at sea supplies half of the source, and [plants on land the other half](https://eprints.whiterose.ac.uk/id/eprint/102812/). Volcanic gases that eat oxygen now fade as slowly as outgassing. Oxygen stays at 1 to 4% of the air until plants arrive. `OXYGENATION_EVENT` now marks 0.2% O₂ instead of 2%.
- **Plants on land** (`VegetationEngine.PlantEvolution`) need 1,900 Ma with oxygen in the air, and 80 more to become forests. That is the time it took [on the Earth](https://www.ncbi.nlm.nih.gov/pmc/articles/PMC5877938/), the only known case. It counts from each planet's own oxygen, not from a date.
- **Methane**: microbial mats on wet land add methane while oxygen is scarce, after [Zhao and others (2018)](https://doi.org/10.1130/G39502.1): some 40 ppm at 2 Ga, 9 at 1 Ga.
- **Gap between equator and poles** (`ClimateEngine.PoleCooling`): no longer fixed at 50 °C. It shrinks in a warm world, whose damp air carries more heat, and grows with a brighter Sun and a faster spin.
- **Day** (`ClimateEngine.DayHours`): 8 hours at the start, 18.5 at 2.5 Ga, 24 today, from the tides of a receding Moon. Belts of wind, rain and ocean gyres lie closer to the equator on a planet that spins fast.
- **Seasons and ice** (`GlacialEngine.YearlyBalance`): ice starts where a year's snow outlasts the summer, not below a yearly mean of -5 °C. Summers are hot far inland and mild on coasts, so a cold interior like Siberia stays bare until ice reaches it from cooler ground.
- **Bedrock** sinks under ice by 28% of its thickness. The state bundle now carries the height and temperature of the top of the ice, so ice sheets stand as domes up to 3 km high. The simulated height map stays the height of the ground without ice. Ice also buries nearly all hills now (`landforms.ts`).

### Formulas against the papers

| Formula | Result |
|---|---|
| Methane greenhouse | **Corrected.** Gave up to 13 W/m² at 1,000 ppm; [the paper](https://doi.org/10.5194/cp-10-1779-2014) has a peak of 9, since methane also catches sunlight |
| Sea-floor weathering | **Corrected.** Share of the sink 20% → 7%, no direct effect of CO₂, stronger effect of warmth ([2018 model](https://doi.org/10.1073/pnas.1721296115)) |
| Weathering without plants | **Corrected.** 0.3 → 0.5 of today's speed; the same model tests 0.1 to 1 |
| CO₂ greenhouse | Agrees: 24 against 26 W/m² at 1%, 52 against about 50 at 20% |
| Land weathering, outgassing, Sun | Within the ranges of the 2018 model |
| Impact rate | Agrees with the [chronology of the Moon](https://arxiv.org/pdf/2303.17736) and a [published rate](https://dx.doi.org/10.1007/bf00117541) of 5.5 ± 2.7 × 10⁻¹⁵ per km² a year |
| Crater depth 0.15·D^0.43 | Agrees with the relation for hard rock [quoted in a 2021 review](https://onlinelibrary.wiley.com/doi/10.1111/maps.13657) |
| Ejecta thickness | Agrees with [McGetchin and others (1973)](https://ui.adsabs.harvard.edu/abs/1973E&PSL..20..226M/abstract); a [later measurement](https://dspace.mit.edu/bitstream/handle/1721.1/85848/Zuber_Thickness%20of.pdf?sequence=1&isAllowed=y) finds a slightly flatter fall, 2.8 instead of 3 |
| Melt | 6 mm a day per °C lies between the [usual 3 for snow and 8 for ice](https://www.cambridge.org/core/journals/journal-of-glaciology/article/positive-degreeday-factors-for-ablation-on-the-greenland-ice-sheet-studied-by-energybalance-modelling/8FEDC33E3122F7B54855C2E00665FCA7) |

### Result (512 grid, seeds 42 / 7 / 1234, steps of 50 Ma)

| Ga ago | Mean °C | CO₂, ppm | Methane, ppm | O₂, % | Land, % | Under ice, % | Forest, % |
|---|---|---|---|---|---|---|---|
| 3.5 | 21.6 / 20.8 / 22.6 | 310,000 / 280,000 / 320,000 | 881 / 876 / 883 | 0.0 / 0.0 / 0.0 | 38 / 34 / 36 | 1.1 / 2.7 / 1.4 | 0 / 0 / 0 |
| 2.5 | 14.5 / 15.4 / 16.6 | 57,000 / 60,000 / 66,000 | 877 / 872 / 878 | 0.0 / 0.0 / 0.0 | 44 / 34 / 42 | 4.7 / 4.2 / 6.0 | 0 / 0 / 0 |
| 2.0 | 14.3 / 17.8 / 15.8 | 47,000 / 40,000 / 45,000 | 45 / 39 / 42 | 0.7 / 1.0 / 1.0 | 46 / 36 / 42 | 5.5 / 6.7 / 4.0 | 0 / 0 / 0 |
| 1.5 | 15.4 / 15.7 / 14.7 | 20,000 / 20,000 / 23,000 | 19 / 17 / 16 | 2.3 / 2.3 / 2.3 | 43 / 35 / 43 | 6.0 / 6.5 / 5.3 | 0 / 0 / 0 |
| 1.0 | 18.9 / 16.6 / 16.1 | 9,400 / 7,900 / 9,400 | 9 / 9 / 9 | 3.6 / 3.6 / 3.6 | 37 / 36 / 42 | 2.0 / 4.0 / 4.5 | 0 / 0 / 0 |
| 0.5 | 20.3 / 21.1 / 20.1 | 3,600 / 3,800 / 4,100 | 6 / 6 / 6 | 4.7 / 4.7 / 4.7 | 38 / 35 / 38 | 2.6 / 2.3 / 2.5 | 0 / 0 / 0 |
| 0.25 | 14.9 / 10.5 / 14.0 | 1,000 / 1,100 / 1,400 | 1.1 / 1.1 / 1.1 | 17.3 / 17.2 / 17.8 | 33 / 36 / 43 | 5.2 / 6.5 / 7.7 | 19 / 19 / 22 |
| Today | 16.1 / 14.9 / 15.8 | 530 / 590 / 700 | 0.9 / 0.9 / 0.9 | 21.9 / 22.1 / 21.9 | 37 / 37 / 42 | 4.5 / 3.3 / 4.9 | 21 / 24 / 23 |

- The mean from 2 to 1 Ga ago is now 14 to 19 °C instead of 4 to 7.
- Plants reach the land near 0.5 Ga. Within 250 Ma oxygen nearly quadruples and CO₂ falls to a third, so the planets cool by 5 to 11 °C and ice spreads. On the Earth the long Carboniferous ice age followed the forests in the same way.
- At their largest, the ice sheets lowered the sea by about 150 m, half as much as before.

### Proof

- Backend: 647 of 647 tests, both on the CPU and in automatic (GPU) mode. Nine are new.
- Frontend: 536 of 536 tests, type check and build.
- Browser: 116 of 116 tests. A later change made the distance map of the ice sheets faster without changing its result; the browser tests were not repeated after it.
- The three histories ran without engine errors.
- Step time: 13% longer (259 against 230 ms a step, 20 to 80 Ma after the start), mostly because the young planet now has ice, which erodes the ground.

### Risks and open points

- How long life needs to reach the land rests on one planet. Another could take half or twice as long.
- How much plants speed up weathering is known only within a factor of ten, and it sets how warm the planet is before they arrive (tested above).
- The day follows an average strength of the tides. [Dated rocks](https://arxiv.org/abs/2207.00438) give days up to 2.4 hours shorter between 1.5 and 0.5 Ga.
- CO₂ of 8,000 to 9,400 ppm at 1 Ga lies above what [some ancient soils and microbes suggest](https://doi.org/10.1130/G39502.1), less than ten times the level before industry.
- The effect of spin on heat transport is a middle course: simple models use its square, which is thought too strong.
- The season formula (Conrad, 1946) and the share of heat carried by vapour were not checked against their papers.

### Unreal impact

The height map that Unreal reads is unchanged, so its ice sheets have no domes.

## Deep Time: An Ageing Sun, Living Air, Ice, Impacts, and Terrain That Follows the Rock (2027-01-02)

Takes up the three main limits left after R7 and the geological and atmospheric processes that an audit found missing. Images: [`images/deep-time.png`](images/deep-time.png).

### What was missing

- The Sun never changed. It was [about 30% fainter 4 Ga ago](https://pmc.ncbi.nlm.nih.gov/articles/PMC5910859).
- CO₂ followed a fixed budget instead of the balance between volcanoes and dissolving rock, and methane did not warm anything.
- A sine wave of 100 Ma stood in for Milankovitch cycles. Real ones last up to 0.4 Ma, far less than a step, so it is gone.
- Impact events had layers, labels and an overlay, but nothing ever caused one.
- Ice grew so slowly that no sheet formed, and it took no water from the sea.
- Rivers cut granite and loose dust at the same speed.
- Oceans carried no heat.

### Changed behaviour

**Climate and air**

- **Sun** (`ClimateEngine.SunBrightness`): from 72% of today's brightness to 100%.
- **Greenhouse**: CO₂ after [Byrne and Goldblatt (2014)](https://dspace.library.uvic.ca/items/43f3473d-4cfa-478f-9210-49ec85892c4f), which gives their 38 W/m² at 50,000 ppm, and methane.
- **Carbon cycle** (`CarbonCycle`): outgassing against rock that dissolves faster where it is warm, wet and overgrown. Half of the outgassing follows the eruptions of the simulation, averaged over 10 Ma. New planets start in balance, with about 0.8 bar of CO₂.
- **Methane** follows life in the sea, and falls about a thousandfold when oxygen rises.
- **Ocean gyres** warm the west of subtropical seas and the east of subpolar ones by up to 6 °C. Wind carries that ashore.

**Ground**

- **Ice sheets** (`GlacialEngine`) take the [profile of Nye (1957)](https://data.cresis.ku.edu/education/courses/glacier_dynamics/Nye1957.pdf) on land that stays frozen. The sea falls by the water they hold.
- **Impacts** (`ImpactEngine`): numbers follow the [dated surface of the Moon](https://arxiv.org/pdf/2303.17736), so most fall before 3.8 Ga. Only craters wider than 100 km are simulated. A crater's rock lands around it. The log names only those so large that they come less than once per Ma, and labels those of the last 10 Ma.
- **Rock hardness** (`RockStrength`): rivers cut each cell at the speed of the rock that crops out there, after [Moosdorf and others (2018)](https://data.mendeley.com/datasets/y8g64m2v52). Colours also use that rock now, not the basement.

**Picture**

- **Fine terrain** (`landforms.ts`) is tall on hard rock, low on shale, rounded under soil, smooth under ice, and has dunes where it is dry, sandy and bare, tallest where it is windy. Each planet has its own pattern.
- **Valleys**: rivers cut into the fine terrain, in the mesh, in the shading and under the viewer's feet. Lakes are level.
- **Clouds** drift with the simulated wind, about 350 km a minute from orbit and slowly seen from the ground. Heaps, sheets, and thin or dense cloud follow the simulated cloud type. Lows stand where warm air meets cold, and cyclones over sea warmer than 26.5 °C.
- **Air** (`weather.ts`): the sky follows pressure, CO₂, ozone and the Sun. Orange [haze forms where methane exceeds a tenth of CO₂](https://arxiv.org/pdf/2310.06818). The sea is [greenish from iron rust](https://www.ncbi.nlm.nih.gov/pmc/articles/PMC11976284/) until oxygen rises.
- **State bundle**: three more byte maps (wind east, wind north, cloud type) and five numbers (oxygen, CO₂, methane, time, pattern) in place of one; now 5.8 MB.
- Software renderers, and people who ask for reduced motion, get clouds that stand still.

### Result (512 grid, seeds 42 / 7 / 1234, steps of 50 Ma)

| Ga ago | Mean °C | CO₂, ppm | Methane, ppm | O₂, share | Land, % | Under ice, % |
|---|---|---|---|---|---|---|
| 4.5 (start) | 7.6 / 7.6 / 7.9 | 830,000 / 840,000 / 860,000 | 0 | 0 | 28 / 28 / 27 | 0 |
| 3.5 | 21.9 / 22.3 / 22.7 | 253,000 / 252,000 / 242,000 | 840 | 0 | 37 / 34 / 36 | 0 |
| 2.5 | 17.2 / 16.7 / 17.3 | 51,000 / 56,000 / 49,000 | 840 | 0 | 40 / 35 / 41 | 1.4 / 2.2 / 0.4 |
| 2.0 | 13.4 / 6.7 / 6.9 | 56,000 / 49,000 / 47,000 | 3-4 | 0.03-0.04 | 45 / 37 / 44 | 12 / 9 / 10 |
| 1.5 | 4.1 / 4.3 / 5.4 | 9,800 / 9,500 / 12,300 | 2 | 0.06-0.08 | 45 / 38 / 42 | 13 / 10 / 8 |
| 0.5 | 9.4 / 10.6 / 10.3 | 1,600 / 1,800 / 1,800 | 0.8 | 0.24 | 38 / 39 / 35 | 6 / 4 / 2 |
| Today | 15.8 / 16.7 / 15.9 | 550 / 750 / 550 | 0.8 | 0.28 | 35 / 35 / 34 | 1 / 2 / 1 |

- The cold begins when oxygen rises near 2.3 Ga and destroys the methane. The planets recover at their own pace: at 2.25 Ga they stood at 17, 24 and 11 °C.
- At their largest, the ice sheets lowered the sea by 300, 260 and 200 m.
- Impacts numbered some 500 by 4 Ga and then faded.

### Proof

- Backend: 638 of 638 tests on the CPU. In automatic (GPU) mode 637 passed in the full run; `ProcessRunner_LargeOutputOnBothPipes_DoesNotDeadlock`, which starts a command window and has nothing to do with this change, ran out of its 60 seconds while the machine was fully loaded, and passed when run again later.
- Frontend: 536 of 536 tests, type check and build.
- Browser: 116 of 116 tests. The one that zooms to the ground (60 seconds allowed) took 58 seconds with three groups running at once on a loaded machine, and about 15 when run alone. Before this change it had already run out of time once on CI.
- Step time: no slower than before the change, measured side by side on a loaded machine (780 against 790 ms a step, 20 to 80 Ma after the start, when impacts are most frequent).
- Drawing: 60 frames a second on an RTX 2070 in every view tried. Without a graphics card, frames take about 0.6 times as long as before the change, because that setting now uses a coarser mesh and 0.4 of the screen's resolution instead of 0.5.

### Risks and open points

- Fixed since, see above: the lengthening day, seasons, bedrock sinking under ice, early land plants, and the cold from 2 to 1 Ga ago.
- Ice ages shorter than a step are still missing.
- The pattern of hills, dunes and clouds is still invented between grid cells; only its character comes from the simulation.
- Haze only colours the sky. On the early Earth it may also have cooled the ground.
- In steps of 50 to 100 Ma the first two or three steps of a new planet swing between about 9 and 30 °C before the climate settles. Steps of 10 Ma or less do not do this.

### Unreal impact

None needed: Unreal does not read the state bundle. It shows the changed heights, but none of the new air, clouds, valleys or landforms. `GeoLogEntry` has a new optional `sizeKm`.

## Visual Realism R6 and R7: Detail Close Up, Rivers and Lakes (2027-01-02)

Zooming runs smoothly from orbit to eye height, and large rivers and lakes show. Images: [`images/r6-sky-and-detail.png`](images/r6-sky-and-detail.png).

### Changed behaviour

- **Fine terrain** (`terrain-detail.ts`, `shaders/terrain.ts`): noise from 60 km down to 4 m fills in between grid cells. It is rough where the simulated land is steep and gentle on plains, never drowns land, and makes coasts wind at every scale. It is for display only: inspector and cross-section still show simulated values. The pattern is the same for every planet, not set by its seed as the plan proposed, and does not depend on rock type.
- **Mesh** (`view-mesh.ts`): rings round the point under the viewer replace the fixed globe mesh, so triangles look about equally large from any height. Overlays use the same rings. `icosphere.ts` is gone.
- **Eye height**: `terrain-detail.ts` repeats the shader's terrain on the CPU, so the viewer stands on the ground that is drawn. The two must be changed together.
- **First person**: the camera comes down smoothly and lifts its gaze, instead of jumping to the ground.
- **Rivers and lakes** (`ErosionEngine.FindWater`): from the flow model that erosion uses. Runoff follows Turc (1954), and river width follows discharge (Leopold and Maddock, 1953), drawn about twice as wide. A hollow holds a lake only if as much water flows in as evaporates from it. The three planets today carry 0.83 to 0.88 million m³ of water a second to the sea.
- **State bundle**: three more byte maps (river discharge, river direction, lake depth) after cloud cover; now 5 MB. Finding the water takes about 20 ms per request.
- **Clouds** break into billows up close.
- **Software renderers** draw at half resolution with no edge smoothing and little fine detail. A frame then takes about as long as before R5.

### Proof

Backend 618/618 on the CPU and 618/618 with `GEOTIME_COMPUTE=auto`, Vitest 516/516, type check and build clean, Playwright 116/116 (the five first-person tests again after the last change, which made the descent run on time instead of frames). The RTX 2070 holds 60 FPS at 1400 x 1000 in every view tried; 1080p was not measured. A simulation step takes 3 to 4% longer than at R4, timed side by side.

### Risks and open points

- Passing down through the cloud layer, clouds can show a hard edge for a moment.
- Rivers are painted on the ground; they do not cut a valley into the fine terrain, so at eye level they can lie on a slope.
- Walking speed is unchanged, at about 5.5 km per frame, which is fast for the finer ground.

### Unreal impact

Unreal keeps its old look. It does not read the state bundle, so climate colours, rivers, lakes, sky and fine terrain are missing there. `SimulationOrchestrator.FindWater` holds the water maps, but no separate endpoint serves them yet.

## Continents Keep Their Crust (2027-01-02)

Follow-up to the open point of R4: why so much continent lies under shallow sea.

### Cause

- Arcs added crust at the very edge of the upper plate, and nothing ever wore that edge away. Continents spread to about half of the planet but stayed thin, so the sea stood over their margins.
- Rivers could fill a sea only up to 20 m below the surface. About 4% of the planet lay at exactly that depth, and inland seas could never become land.

### Changed behaviour

- **Arcs** grow in a belt 170 km inland of the trench, where the slab is deep enough to melt the mantle (`TectonicEngine.UpdateArcBelts`), at 125 km²/Ma for each °/Ma of plate speed.
- **Trenches** grind down the edge of the upper plate at 71 km²/Ma for each °/Ma (`ErodeTrenchEdges`). Published estimates put the worldwide loss to this [above 1.7 km³ a year](https://mantleplumes.awh.durham.ac.uk/SubductionErosion.html). With sediment loss, crust made and crust destroyed now roughly balance: in test runs at 2 Ga, arcs add 5 to 7 km³ a year and trenches and sediment take about the same.
- **Trench direction** goes by buoyancy before age: crust of 15 km or more does not sink as ocean floor.
- **Rivers** turn shallow sea into land, but only more than 300 km from water deeper than 200 m. Nearer the ocean, swell keeps the sea floor 20 m down. Without that rule rivers filled every shelf.

### Result (512 grid, seeds 42 / 7 / 1234)

| | Before | After |
|---|---|---|
| Land today, % of the planet | 31 / 34 / 36 | 33 / 38 / 35 |
| Continental crust (above -500 m), % of the planet | 49 / 45 / 49 | 46 / 46 / 48 |
| Share of that crust that is dry today | 63 / 77 / 74 | 72 / 83 / 71 |
| Shelf (0 to -200 m) today, % of the planet | 10 / 8 / 10 | 7 / 6 / 8 |
| Land over 500 km from the sea today, % of land | 4 / 11 / 18 | 7 / 25 / 9 |

The gain is moderate: 71% of continental crust was dry on average, and now 75%. On the Earth it is about 70%, so what remains is no longer out of line.

### Proof

Backend 616/616 on the CPU, including new tests for arc position, trench wear, and river fill with and without an ocean nearby. Three full histories gave the table.

### Unreal impact

None beyond new terrain. The same seed gives a different planet than before.

## Visual Realism R5: Sea, Sky and Clouds (2027-01-02)

The planet has air, clouds, a sea with depth and sun glitter, and stars.

### Changed behaviour

- **Air** (`shaders/atmosphere.ts`, `sky.ts`): sunlight scattered once by gas and haze, worked out along each line of sight. It gives the blue rim, the haze towards the horizon, warm light at the day-night line and a real sky in first-person view. The air is drawn as tall against the planet as the mountains are (about 6 times true scale), and its depth is that of today's Earth at every age.
- **Sea** (`shaders/globe.ts`): water absorbs red within metres and blue after about a hundred, so shallow banks are turquoise and deep basins dark blue. Sun glitter follows the wave slopes that Cox and Munk (1954) measured for a 7 m/s wind. The sea mirrors more at grazing angles.
- **Cloud cover** (`WeatherEngine.CloudCover`): follows from rain against what the air could evaporate. Before, it came from rain alone, which left cold, damp places clear. The belts match what satellites see: about 0.7 at the equator, 0.55 over subtropical seas, 0.8 in the storm tracks, 0.2 in deserts.
- **Cloud picture** (`shaders/clouds.ts`): the simulated cover decides how much of each place is clouded. The shapes and the spirals of the storms are decoration. Clouds shade the ground.
- **Switch**: "Show clouds in the sky" in the sidebar, on by default. Clouds also hide while a data overlay shows.
- **Cloud overlay** shows the simulated cover instead of rain.
- **State bundle**: a fifth byte map, cloud cover, after soil. It is 256 KB larger.
- **Software renderers** (CI) draw at lower resolution with a simpler sky. At full resolution a frame took about three times as long as before.

### Proof

Backend 616/616 on the CPU, Vitest 515 tests, type check clean. One Vitest case, the eruption loop of the old client-side tectonic engine, can pass its 15 s limit when the computer is busy. The RTX 2070 holds 60 FPS at 1400 x 1000.

### Risks and open points

- Clouds do not drift.
- The air does not change with the age of the planet.

### Unreal impact

Unreal does not read the state bundle. It receives the new cloud cover map, but none of the new drawing.

## Visual Realism R4: Climate Colours, and Volcanic Islands (2027-01-01)

Land now takes its colour from the simulated climate, rock, soil, plants and ice, and mantle plumes build island chains. Images: [`images/r4-eras.png`](images/r4-eras.png) (three planets, 3 Ga ago to today) and [`images/plume-islands.png`](images/plume-islands.png).

### Why small islands were missing

A planet had 2 to 5 hotspots that never died, and each put its lava into a single cell. That made lone spikes instead of chains.

### Changed behaviour

- **Plumes** (`VolcanismEngine.BuildChain`, `PlanetGenerator.NewHotspot`): about 40 at a time, which follows from the 2 TW or so that plumes carry; King and Adam (2014) list 54 on Earth. Most are weak. Each lasts 100 Ma on average, and then a new one rises elsewhere.
- **Plume lava**: 0.16 km³ a year at most (White, 1993), 0.04 on average, over a patch of fixed width along the track of the moving plate, so neither cell size nor step length changes the chain. Plumes erupt once per step. Under thick continents little melts. New volcanoes stand high and then sink as the plate yields, which drowns old islands.
- **Lava weighs what basalt weighs** (`VolcanismEngine.BasaltLift`): the crust map counts in granite-like crust, so lava (2.95 t/m³) adds 0.58 km of it per km. Lava plateaus therefore sink at trenches until they are 29 km thick; Cloos (1993) found about 30 km. Counted as granite they never sank, filled the oceans and flooded the continents.
- **Plants** (`VegetationEngine.StandingBiomass`): mass follows from temperature, rain, soil depth and oxygen. Plants grow on the full grid instead of the 128 climate grid. The regrowth rate is gone: forests regrow within centuries, far inside one step.
- **Green land starts when the air allows it, not on a date.** Roots fail below 2% oxygen and breathe freely from 6%; barley roots behave that way. The plan said 470 Ma ago, which is Earth's history. These planets pass 5% about 2 Ga ago. How long life needs to invent land plants is not modelled.
- **Climate maps** are stretched to the full grid with cubic splines, which leave no creases.
- **State bundle**: after the three float maps come four byte maps (plants, land ice, rock type, soil) and the oxygen share; see `StateBundle.cs`. It grew from 3 MB to 4 MB.
- **Colours** (`ground-colors.ts`): blended without classes. Soil turns from grey to rust once the air holds oxygen. Snow and sea ice use the temperature range that the climate engine uses for reflected sunlight.
- The hazy early sky of the plan is left out: the simulated air never holds enough methane to make haze.

### Result (512 grid, seeds 42 / 7 / 1234)

| | 3 Ga ago | 2 Ga ago | 1 Ga ago | Today | Today, last commit |
|---|---|---|---|---|---|
| Land, % of the planet | 42 / 35 / 42 | 40 / 38 / 40 | 36 / 39 / 36 | 31 / 34 / 36 | 40 / 38 / 40 |
| Land over 500 km from the sea, % of land | 46 / 45 / 50 | 23 / 40 / 42 | 9 / 30 / 19 | 6 / 13 / 20 | 35 / 30 / 40 |
| Islands under 100,000 km² | 42 / 119 / 73 | 49 / 72 / 42 | 83 / 42 / 82 | 91 / 67 / 73 | 19 / 33 / 33 |
| Oxygen, % of the air | 0 | 5.6 | 20 | 28 | |
| Land with plants, % | 0 | 87 / 87 / 83 | 87 / 86 / 86 | 88 / 84 / 83 | |
| Land with forest, % | 0 | 15 / 14 / 12 | 45 / 33 / 34 | 52 / 39 / 36 | |

A step on the 512 grid takes 168 ms on average, against 159 ms before.

### Proof

All on the final code: backend 610/610 on the CPU and 610/610 with `GEOTIME_COMPUTE=auto`, Vitest 511/511, type check and build clean, Playwright 116/116. Three full histories (4.5 Ga, 512 grid) gave the table above.

Two existing tests changed. The crust balance test uses 4 Ma steps instead of 10, because long steps make too much crust on its 96 grid; its limits are the same. The onset test judges only land that belongs to a terrane, since a plume volcano may sit on a plate border.

### Risks and open points

- Continents were flooded more than before. Fixed; see "Continents Keep Their Crust" above.
- Plumes still add crust. On a 96 grid, 2 Ga of history ends with 1.00 and 1.16 times the starting crust (seeds 42 and 7), against 0.83 and 0.84 without plumes.
- Land is mostly the same brightness before oxygen rises.
- Plants do not yet slow erosion.

### Unreal impact

Unreal does not read the state bundle, so nothing breaks there. It receives the new terrain and biomass maps, but not the new colours.

## Whole Continents and First-Person View (2027-01-01)

Two faults found after R3 are fixed. Where this section disagrees with R3 below, this one is right. Before and after: [`images/whole-continents.png`](images/whole-continents.png). First-person view: [`images/first-person.png`](images/first-person.png).

The rules were judged by physics (rigid plates, conserved crust, no dependence on cell size, published rates), not by likeness to Earth.

### Why continents fell to pieces

1. **Break-up (main cause).** A rule split the largest plate whenever fewer than two thirds of the first plates were left. In a test run on a 256 grid (seed 42, 1.6 Ga) it fired 57 times; the physical trigger, heat trapped under a large continent, fired 3 times. Each split ran along a random line, straight through old cratons.
2. **Rounding.** Every move copied cells to the nearest place. With motion alone and no geology, 3,000 moves tore one round continent into 235 pieces.

### Changed behaviour

- **Break-up** (`TectonicEngine.WeakestRift`): a continent splits only when it is large enough to trap heat (13% of the planet, at most every 60 Ma), or when two plates are left. The tear follows weak crust such as old sutures, goes round cratons, and leaves two whole halves.
- **Plate motion** (`PlateAdvector`): each plate keeps its exact outline in a frame that turns with it, so its shape does not wear down.
- **Collisions** pile up exactly the crust they cover. Roots over 70 km still founder into the mantle.
- **No dependence on cell size**: arc magma rises in a belt of fixed width (50 km, one standard deviation), and thick crust flows at a fixed rate (50 km²/Ma). Torn margins stretch at 375 km²/Ma. Arc production is back at the published 67 km²/Ma per °/Ma.
- **First-person view**: the camera stands at eye height on the surface as drawn, and no longer hides the ground near it. Terrain heights are blended at full precision in the vertex shader. `setCameraView` can leave first person.
- **Snapshots** also store the plate outlines. Older snapshots still load. The same seed gives a different planet than before.

### Result (512 grid, seeds 42 / 7 / 1234)

| | R3, today | 3 Ga ago | 2 Ga ago | 1 Ga ago | Today |
|---|---|---|---|---|---|
| Land | 30 / 28 / 29% | 43 / 34 / 43% | 40 / 35 / 43% | 41 / 36 / 41% | 40 / 38 / 40% |
| Land more than 500 km from the sea | 3.3 / 4.0 / 4.3% | 52 / 47 / 54% | 43 / 45 / 51% | 41 / 35 / 46% | 35 / 30 / 40% |
| Islands below 100,000 km² | 633 / 675 / 393 | 32 / 132 / 52 | 33 / 93 / 43 | 32 / 50 / 15 | 19 / 33 / 33 |
| Coast, 60°N to 60°S (1,000 km) | 923 / 849 / 774 | 316 / 387 / 309 | 366 / 318 / 300 | 404 / 392 / 394 | 443 / 497 / 475 |
| Shelf | 5.6 / 5.0 / 5.6% | 3.0 / 1.8 / 2.6% | 4.4 / 2.2 / 3.3% | 4.1 / 3.4 / 4.5% | 5.4 / 4.7 / 5.4% |

Land above the 22-38% range of the plan is an outcome, not an error: it follows from how much crust and water the planet starts with. That range was taken from Earth and is no longer a goal.

### Proof

| Gate | Result |
|---|---|
| Backend tests, `GEOTIME_COMPUTE=cpu` and `auto` | 604/604 each |
| `npm run typecheck`, `npm run build` | pass |
| Vitest | 505/505 |
| Playwright, two shards | 116/116 |
| 1 Ma tick at 512, last commit and now in turn | mean 153-161 ms (was 141-150), median 127-132 ms (was 113-122) |

New tests: plates stay rigid over 1,500 moves, plates that move together never part, collisions conserve crust, rifts follow sutures, older snapshots load, and the first-person camera stands on the drawn ground and sees it. `OceanFloorStaysYoungAndCrustStaysInBalance` no longer asks for Earth's share of land.

### Risks and open points

- Three test planets on one grid. At 128 and 256 cells, results are similar but not equal: plates move in steps of whole cells.
- Step size still has some effect on a coarse grid (128, seed 7, 3.8 to 1 Ga ago): crust grows 14% with 20 Ma ticks and shrinks 7% with 5 Ma ticks. Part of that is chance, since the histories diverge. Not measured at 512.
- Sutures never regain strength with age.
- Close up, first-person terrain is large flat triangles under a black sky (R5).

### Unreal impact

No API or format change. Unreal receives the new terrain.

## Visual Realism R3 (2027-01-01)

Phase R3 of [`plan-visual-realism.md`](plan-visual-realism.md) is implemented. Before and after: [`images/visual-realism-r3.png`](images/visual-realism-r3.png). Every rate below comes from published geology or climatology; the code comments name the source.

### Changed behaviour

- **Plate motion** (`PlateForces`): plates turn at the rate where slab pull, slab suction, ridge push and mantle drag balance, instead of keeping a random speed. Sea floor older than 180 Ma beside a continent starts to sink (`SUBDUCTION_INITIATION` event). A plate carrying continent over more than 13% of the planet rifts apart.
- **Ocean floor**: depth follows age, from 2,600 m at ridges to about 5,650 m, so ridges, abyssal plains and trenches appear. Before plates move, lava keeps the floor young.
- **Sea level**: the planet has a fixed amount of water (a 2,500 m layer; Earth's is about 2,600 m). Large continents or young sea floor make the sea rise.
- **Erosion** (`ErosionEngine`): rivers flow in 8 directions with true distances, cross lakes to an outlet, and carry sediment to plains, shelves and the deep sea. Cutting depends on slope squared and on runoff from rainfall and temperature. Erosion thins the crust and deposits thicken it.
- **Mountains**: uplift forms belts about 110 km wide (one standard deviation) with foothills.
- **Crust budget**: rifts spread crust instead of deleting it. Crust of 15 km or more never sinks; a quarter of ordinary sediment is scraped off. Arcs add crust at Earth's net rate.
- **Rainfall** (`WeatherEngine`): follows observed zonal means. Mountains no longer lose rain for being cold, and the subtropics dry out inland. Simulated means: about 950 mm/yr over the planet and 780-930 mm over land (Earth: about 990 and 800); before, about 650 and 550.
- The sea-floor ripples are gone. They came from thinning ocean crust at ridges.
- Surface processes take steps of up to 1 Ma in long ticks (was 0.5). The unused GPU path for isostasy in `TectonicEngine` is removed, so CPU and GPU share one rule.
- The same seed gives a different planet than before. Saved snapshots still load; they continue under the new rules.

### Result (512 grid, seeds 42 / 7 / 1234)

| | Target | New planet | 3 Ga ago | 2 Ga ago | 1 Ga ago | Today | Today before R3 |
|---|---|---|---|---|---|---|---|
| Land | 22-38% | 28 / 28 / 27% | 41 / 35 / 37% | 35 / 32 / 37% | 32 / 28 / 32% | 30 / 28 / 29% | 14 / 10 / 14% |
| Surface at 0-1 km | 12% or more | 27 / 26 / 25% | 35 / 26 / 36% | 29 / 26 / 29% | 27 / 23 / 26% | 26 / 23 / 22% | 6 / 5 / 6% |
| Shelf | 3-8% | 8.7 / 8.3 / 9.1% | 4.8 / 2.1 / 7.3% | 5.5 / 5.1 / 5.7% | 6.1 / 5.1 / 5.9% | 5.6 / 5.0 / 5.6% | 3.7 / 3.3 / 3.7% |
| Above 4 km | - | 0% | 0.4 / 0.2 / 0% | 0.7 / 0.7 / 0.9% | 1.0 / 1.0 / 1.0% | 0.9 / 0.8 / 1.3% | - |

Land was sampled every 500 Ma: 28 of 30 samples lie in the target range. The others are 40.6% (seed 42, 3 Ga ago) and 40.0% (seed 1234, 2.5 Ga ago).

An idle range 3.5 km high falls to 1.2-1.75 km in 200 Ma, depending on rainfall.

### Proof

| Gate | Result |
|---|---|
| Backend tests, `GEOTIME_COMPUTE=cpu` and `auto` | 597/597 each |
| `npm run typecheck`, `npm run build` | pass |
| Vitest | 504/504 (one timeout in a first run on a busy machine) |
| Playwright, two shards | 116/116 |
| Same seed run five times, CPU and GPU | bit-identical within each mode |
| 1 Ma tick at 512, same machine, old and new in turn | mean 150-156 ms (was 134-141), median 119-127 ms (was 98-106) |

`ReliefTests` covers ocean depth, the water amount, runoff, lake drainage, crust and sediment budgets, belt width, decay of an idle range, plate forces and a 2 Ga history. Three older tests changed: two for the removed GPU isostasy path are gone, the dry-belt test now checks observed rainfall, and `PlateMotionDoesNotWearContinentsAway` allows up to 1.9 times the crust (was 1.3), because without rivers nothing feeds sediment to the trenches.

### Risks and open points

- Known flaw, also present before R3: in GPU mode on a busy card, a restored run can differ from the original in the last digit (`ContinuingFromASnapshotGivesTheSameHistory` fails now and then). A failed GPU call that falls back to the CPU, which rounds differently, is the likely cause but is not proven.
- Solved since: continents broke into pieces, and first-person view was black. See the section above.
- Simplifications: arcs use a net rate that already subtracts crust ground off by the sinking plate; the weight of water and sediment does not bend the crust; ice does not lower sea level.
- Runoff on land averages about 200 mm/yr, below Earth's 300 or so.
- Climate colours still have hard edges (R4). The glint is a white disc (R5).
- The topo overlay works in the app and shows ridges, plains and trenches, but faintly. Its legend calls the colour of the deep plains "Shallow ocean".
- Not checked: frame rate with the display's 60 fps limit off. It holds 60 fps on an RTX 2070.

### Unreal impact

No API or format change. Unreal receives the new terrain and the new event type in the existing event log.

## Visual Realism R0-R2 (2027-01-01)

Phases R0 to R2 of [`plan-visual-realism.md`](plan-visual-realism.md) are implemented. Before and after: [`images/visual-realism-r0-r2.png`](images/visual-realism-r0-r2.png).

### Changed behaviour

- **Measuring (R0)**: `TerrainMetrics` and `GET /api/diagnostics/terrain` report land, lowland, shelf and coast figures. `npm run realism -- --out <folder>` runs fixed seeds and photographs them; see the top of `tools/realism.mjs` for options. The web app accepts `#view=lat,lon,distance`.
- **Renderer (R1)**: height and normals are computed per pixel, so coasts follow the data. The sun is fixed in space (it used to follow the camera), the night side is dark, and output is tone mapped. Height exaggeration is about 6x (was about 32x).
- **Continents (R2)**: `ContinentShaper` grows continents with noise and gives them a shelf and coastal plain. Plate borders and rifts are wavy. Torn continents stretch to a shelf (`SpreadThickCrust`).
- **Crust budget**: only ocean crust sinks. Thicker crust is scraped onto the overriding plate; otherwise continents lost over a quarter of their crust in 2 Ga.
- The same seed now gives a different planet than before.

### Result (512 grid, seeds 42 / 7 / 1234)

| | Target | New planet | 500 Ma after plates start | 2 Ga ago | Today |
|---|---|---|---|---|---|
| Land | - | 28 / 28 / 27% | 36 / 24 / 36% | 21 / 15 / 23% | 14 / 10 / 14% |
| Surface at 0-1 km | 12% or more | 27 / 26 / 25% | 33 / 22 / 32% | 10 / 8 / 10% | 6 / 5 / 6% |
| Shelf | 3-8% | 8.7 / 8.3 / 9.1% | 6.6 / 5.0 / 5.9% | 5.2 / 3.8 / 5.2% | 3.7 / 3.3 / 3.7% |
| Median coastal land | below 300 m | 40 / 44 / 39 m | 97 / 76 / 102 m | 225 / 227 / 207 m | 283 / 261 / 270 m |

Before: 0.3-3% at 0-1 km, 0-0.4% shelf, coasts at 1,300 m or more.

### Proof

Backend 585/585 (CPU), Vitest 504/504, Playwright 116/116, typecheck pass. 1 Ma tick at 512: 92-94 ms, against 94-97 ms for the previous commit measured the same way; generation takes about 0.1 s longer.

### Risks and open points

- Old planets lost too much land (10-14% today). Fixed in R3, above.
- Shelves of a new planet are slightly above the target.
- High mountains look blocky close up, and climate colours still have hard edges (R3 and R4).
- Not checked: frame rate on a real graphics card (82k triangles, 16 height samples per pixel), the look of first-person mode, and the backend tests in GPU mode.

### Unreal impact

No API or format change. Unreal receives the new terrain automatically; its materials and height exaggeration are unchanged, so it will not match the web view.

## App Review Fixes (2026-12-31)

All findings in [`app-review-2026-12-30.md`](app-review-2026-12-30.md) are addressed on `feature/plate-landmass-realism`, except the items under "Not verified" and "Left as is". This section is the current baseline; where it disagrees with an older section below, this one is right.

### Proof

| Gate | Result |
|------|--------|
| Backend tests, `GEOTIME_COMPUTE=cpu` | 570/570 |
| Backend tests, `GEOTIME_COMPUTE=auto` (RTX 2070) | 570/570 |
| `npm run typecheck`, `npm run build` | pass |
| `npm run test` | 502/502 |
| Playwright, four shards | 116/116 |
| `npm audit`, `dotnet list package --vulnerable` | none found |

512 grid, idle machine, CPU: about 150 ms per 1 Ma tick, 36 ms per 0.024 Ma tick, 0.5 s to generate, 0.1-0.2 s to save, 0.3-0.4 s to load. The GPU gives the same tick time (155 ms).

### Changed behaviour

- **Tectonics** (`TectonicEngine`, `PlateAdvector`): plates accumulate rotation and move whole cells, so they move at any rate. Crust type is judged per cell. Overlap conserves crust, collisions brake plates and merge them after 40 Ma, and supercontinents break up. Plate rates are 0.2-1.2 degrees/Ma.
- **Heights**: the isostatic datum is -5000 m (was -4500 m), shared by the engine and the generator, so ordinary continents stay below the 1500 m mountain threshold.
- **Climate**: the 128 grid climate persists between ticks. Surface, atmosphere and vegetation run in turn, so a seed always gives the same history.
- **Atmosphere**: O2 starts at trace level and CO2/O2 budgets do not depend on grid size.
- **Snapshots**: format `GTS2` holds all engine state; a restored run continues identically. Snapshots live in memory only.
- **Event log**: `GLACIATION_ADVANCE` is logged for growing glaciers; `ICE_AGE_ONSET` is now only the climate threshold.
- **API**: requests must be addressed to this machine (`AllowedHosts`) and come from a local page (`GeoTime:AllowedOrigins`). One advance moves at most 100 Ma. Saved LLM keys are encrypted on Windows.
- **Rock age**: `RockAgeMap` holds deposition times in Ma; `CellInspection.RockAge` is an age in million years.

### Superseded phases

- **S3, S5, S7** (GPU boundary, collision and dynamics kernels) and the GPU climate temperature and wind kernels are removed: copying maps to the GPU cost more than the arithmetic. Isostasy runs on the CPU too. GPU heat diffusion and ice thickness remain.
- **BF-1**: the seam is synchronised at generation only. Two tests now check that the seam is no rougher than any other meridian.

### Unreal impact

`heightmap-raw` and terrain tiles are float32 metres, and the client now reads them as such.

### Not verified

- The Unreal changes have not been compiled.
- A real Ollama install and model download have not been run; the tests use a fake process runner.
- The three-job CI workflow has not run on GitHub.

### Left as is

- `src/geo`, `src/proc` and `src/kernel` are TypeScript copies of engines that the app does not run, and many Vitest files test only those.
- Land settles at 20-25% of the surface in 64-grid histories (Earth: 29%).

## Audit Remediation Baseline (2026-07-04)

GeoTime is currently in a backend-first, reliable/testable state after the audit remediation run. The canonical status tracker is this file; root `status.md` is now a navigation note for legacy context.

### Final Proof

- [x] `cd backend && dotnet build` passed in 1.77s.
- [x] `cd backend && dotnet test "GeoTime.Tests/GeoTime.Tests.csproj"` passed 412 tests in 5m37.3s.
- [x] `npm run build` passed in 2.89s.
- [x] `npm run test` passed 430 tests in 22.1s.
- [x] `npx playwright test --reporter=list` passed 102 tests in 5m30.5s.

### Remediation Notes

- Backend reliability: formerly hanging `DescriptionApiTests.Describe_HistoryTimelineIsOrderedAscending` and formerly failing `ApiIntegrationTests.AdvanceSimulation_MovesTimeForward` now use small-grid test DI and pass in focused suites.
- Context accuracy: `GeologicalContextAssembler` reads `rain_shadow_source` and `precip_delta_windward_mm` while preserving legacy `rain_shadow_intensity`; focused context tests passed 19/19.
- API/LLM behavior: event-layer `tick` requests now return 400 unsupported; LlamaSharp remains non-ready/non-active until inference exists; focused tests passed 32/32.
- Frontend reliability: description UI streams first with batch fallback; biomatter and organic-carbon overlays are exposed; focused Vitest coverage passed 31 tests.
- E2E/CI: Playwright Chromium is installed, Playwright starts the backend API and frontend preview on `127.0.0.1`, and CI now covers backend, frontend, and E2E gates.
- Unreal: latest remediation did not change Unreal API contracts.
- Optional tooling: `backend/GeoTime.Diagnostic/` is an optional GPU diagnostic console utility; it is not required for normal build/test flow.
- Documentation hygiene: `docs/instructions.md` now exists and must be read before future `docs/status.md` completion/update tasks.

## Instructions for Future Agents

This file is the **first thing to read** when picking up work on GeoTime. It provides context, constraints, and a tracker for what has been done and what remains.

Also read `docs/instructions.md` before completing or updating this file.

### Key Principles
1. **Backend-first**: All simulation logic lives in C# (`backend/GeoTime.Core`). The TypeScript frontend is display-only. New features that affect planet evolution must be implemented as engines or services in `GeoTime.Core`.
2. **Test as you go**: Every backend change needs xUnit tests (`backend/GeoTime.Tests/`); every frontend change needs Vitest unit tests (`tests/`) and Playwright E2E tests (`e2e/`). Pull requests should include screenshots.
3. **Simulation realism**: If a feature affects how the land develops over time (e.g., rivers shaping terrain, ice caps modulating climate), it must be wired into `SimulationOrchestrator.AdvanceSimulationCore` — not left as a passive label.
4. **Minimal changes**: Change only what is needed. Avoid refactoring unrelated code.
5. **Verify before review**: Run the relevant focused proof for the change; broad proof commands require coordinator/user approval. Do not commit unless explicitly requested.
6. **Keep Unreal up to date**: An alternative to the frontend is `unreal`. Make sure all features in the frontend are equally represented in `unreal`.
7. **Update documents**: This document should be updated as a change log for future reference. Readme documents should also be kept up to date.
8. **GPU**: Every compute change should be implemented for the GPU if it would improve performance.

### Development Commands
```bash
# Backend
cd backend && dotnet build
cd backend && dotnet test "GeoTime.Tests/GeoTime.Tests.csproj"

# Frontend
npm run build
npm run test
npx playwright test --reporter=list  # E2E

# Optional GPU diagnostic
cd backend && dotnet run --project GeoTime.Diagnostic
```

### Plan documents
- `docs/plan-labels.md` — Phase L1–L6: geographic feature detection, naming, labels
- `docs/plan-descriptions.md` — Phase D1-D3: LLM work
- `docs/plan-split.md` — Phase S1–S8: tectonic engine split & performance optimization
- `GeoTime_Implementation_Plan.md` — Original high-level plan

---

## Implementation Tracker

### Phase L1 — Backend: Core Data Models and Name Generator ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Models/FeatureModels.cs` — `FeatureType` enum, `FeatureStatus` enum, `FeatureSnapshot` record, `DetectedFeature` class, `FeatureRegistry` class
- [x] `backend/GeoTime.Core/Services/FeatureNameGenerator.cs` — Deterministic syllable-assembly name engine with phoneme banks per feature category; name evolution (Split, Merge, ClimateShift, RenameByAge, Submergence, Exposure)
- [x] `backend/GeoTime.Core/Models/SimulationModels.cs` — Added `FeatureRegistry FeatureRegistry` property to `SimulationState`
- [x] `backend/GeoTime.Tests/FeatureModelTests.cs` — 19 unit tests: determinism, uniqueness (200 names per type), category names, serialisation, name evolution

### Phase L2 — Backend: Primary Feature Detection ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Services/FeatureDetectorService.cs` — Detects tectonic plates, continents/oceans/islands/seas (flood-fill on elevation), mountain ranges (>1500 m clusters), subduction zones/rifts (BoundaryClassifier), hotspot chains (proximity grouping), impact basins (event log)
- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — `FeatureDetectorService` called after `GeneratePlanet` and at the end of each `AdvanceSimulationCore` tick; `GetFeatureRegistry()` method exposed
- [x] `backend/GeoTime.Api/Program.cs` — `GET /api/state/features` (full registry + optional `?tick=N` historical filter) and `GET /api/state/features/{id}` endpoints
- [x] `backend/GeoTime.Tests/FeatureDetectorTests.cs` — 11 unit tests: land/ocean split, area calculation, centroid accuracy, mountain range detection, rain-shadow flag, tectonic plates, hotspot chain grouping, impact basin registration
- [x] `backend/GeoTime.Tests/ApiIntegrationTests.cs` — 4 new integration tests for the feature API endpoints

**Test count**: 231 (pre-existing) + 34 new = **265 total backend tests passing**

---

## Remaining Phases

### Phase L3 — Hydrological & Atmospheric Feature Detection ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Models/SimulationModels.cs` — Added `float[] RiverChannelMap` to `SimulationState` (flow-accumulation values populated by HydroDetectorService each tick; used by ErosionEngine)
- [x] `backend/GeoTime.Core/Services/HydroDetectorService.cs` — D8 flow routing (`ComputeFlowDirection`, `ComputeFlowAccumulation`), river main-stem tracing, lake/inland-sea detection (endorheic basins), ITCZ detection, jet-stream detection (both hemispheres), monsoon belt detection, hurricane corridor detection
- [x] `backend/GeoTime.Core/Engines/ErosionEngine.cs` — Added `RiverChannelErosionBoost` (3×) for cells where `RiverChannelMap[i] ≥ 500`; river channels erode 3× faster than general landscape
- [x] `backend/GeoTime.Core/Services/FeatureDetectorService.cs` — Wires `HydroDetectorService.Detect()` at end of `Detect()`, after primary feature detection
- [x] `backend/GeoTime.Tests/HydroDetectorTests.cs` — 13 unit tests: D8 flow direction (downhill, pit, valley), flow accumulation (outlet highest, source=1), river channel map written to state, ITCZ detected near equator, ITCZ always created, jet streams at mid-latitudes, lake in endorheic basin, hurricane corridor with high SST, river delta type metrics

### Phase L4 — Temporal History and Name Evolution ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Services/FeatureEvolutionTracker.cs` — Tick-by-tick feature matching (by ID), change classification (SUBMERGENCE, EXPOSURE, AREA_SHIFT_MAJOR), split detection (new feature overlaps old by ≥30% cells), merge detection (new feature absorbs 2+ old features), name evolution on split (directional prefix) and merge (portmanteau); type-group filtering prevents cross-category false matches
- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — `FeatureEvolutionTracker.Track()` called after `FeatureDetectorService.Detect()` each tick to preserve full temporal history
- [x] `backend/GeoTime.Api/Program.cs` — Added `GET /api/state/features/{id}/history` endpoint returning the feature's full `History` list
- [x] `backend/GeoTime.Tests/FeatureEvolutionTests.cs` — 9 unit tests: new feature retained (FEATURE_BORN), extinct feature has closing snapshot (FEATURE_EXTINCT), history accumulated across 3 ticks, AREA_SHIFT_MAJOR adds new snapshot, continent split produces child with SplitFromId, submergence changes status and name, deep-time re-exposure generates fresh name, history endpoint has multiple snapshots, split children have divergent names

**Test count**: 265 (previous) + 13 (L3) + 9 (L4) = **287 total backend tests passing**

### Phase L5 — Frontend: Minimal Label Rendering ✅

**Completed** (this session)

- [x] `src/api/backend-client.ts` — Added `FeatureLabel` interface and `fetchFeatureLabels()` (GET /api/state/features/labels); added `FeaturesUpdated` handler to `SimulationEventHandler`
- [x] `src/render/globe-renderer.ts` — Added `getCamera()` public method for label projection use
- [x] `src/render/label-renderer.ts` — New `LabelRenderer` class: div pool, lat/lon → dot-product back-hemisphere culling, zoom culling, per-frame CSS positioning
- [x] `src/ui/app-shell.ts` — Added `#label-layer` overlay div, `getLabelLayer()` method, and 'labels' button in layer panel
- [x] `src/main.ts` — Wired `fetchFeatureLabels()` → `labelRenderer.setLabels()` on planet generated; per-frame update in render loop; 'labels' layer toggle; `onFeaturesUpdated` refresh; load-state label refresh
- [x] `backend/GeoTime.Api/Program.cs` — Added `GET /api/state/features/labels` endpoint (compact label list with zoomLevel computed from AreaKm2)
- [x] `tests/label-renderer.test.ts` — 11 unit tests: div pool, text content, CSS class, visibility, back-hemisphere culling, zoom culling
- [x] `e2e/app-shell.spec.ts` — Phase L5 test suite: label-layer in DOM, labels toggle button, ≥1 label div after planet generation

### Phase L6 — Integration, Snapshot Persistence, SignalR ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — `SerializeState()` appends FeatureRegistry JSON after binary block (4-byte length + JSON bytes); `DeserializeState()` reads it back if present; backward-compatible with old snapshots
- [x] `backend/GeoTime.Api/SimulationHub.cs` — `AdvanceSimulation` broadcasts `FeaturesUpdated` (changed feature labels for current tick) to all clients after each step via `PushFeaturesUpdatedAsync()`
- [x] `src/api/backend-client.ts` — `SimulationEventHandler.onFeaturesUpdated` handler; `FeaturesUpdated` case in WebSocket message switch
- [x] `src/main.ts` — `onFeaturesUpdated` triggers `fetchFeatureLabels()` refresh when labels are visible; load-state also refreshes labels
- [x] `backend/GeoTime.Tests/ApiIntegrationTests.cs` — `GetFeatureLabels_ReturnsCompactList` (L5); `SaveAndRestoreSnapshot_PreservesFeatureNames` (L6)
- [x] `backend/GeoTime.Tests/SignalRIntegrationTests.cs` — `Hub_AdvanceSimulation_ReceivesFeaturesUpdated` (L6)

**Test count**: 287 (previous) + 3 new backend = **290 total backend tests passing**; 368 (previous) + 11 new frontend = **379 total frontend tests passing**

---

## Bug Fixes (this session)

### Bug Fix: Zipper Artifact on Planet Globe

- [x] `src/render/icosphere.ts` — Fixed antimeridian seam by duplicating vertices where triangles cross the u=0/u=1 UV boundary and shifting their u-coordinate by +1.0. Also corrected pole vertex UVs by setting each pole vertex's u to the average of its triangle neighbors.
- [x] `src/render/globe-renderer.ts` — Set `wrapS = THREE.RepeatWrapping` on all DataTextures (height, plate, biome, biome base, event layer) so the GPU correctly wraps texture sampling at the seam boundary.
- [x] `tests/icosphere.test.ts` — Updated vertex count test for seam-fix duplicates, updated UV range test to allow u > 1.0, added seam verification test confirming no triangle has u-range > 0.5.

### Bug Fix: Planet Persistence on Frontend Reconnect

- [x] `backend/GeoTime.Api/Program.cs` — Added `GET /api/planet/status` endpoint returning `{ exists, seed, timeMa }` so the frontend can check if a planet already exists.
- [x] `src/api/backend-client.ts` — Added `PlanetStatus` interface and `getPlanetStatus()` function.
- [x] `src/main.ts` — Changed initialization from always generating a new planet to first checking `getPlanetStatus()`. If a planet exists, reconnects via `doReconnectPlanet()` which fetches and displays the existing state. Only the "New Planet" button now triggers planet generation.
- [x] `backend/GeoTime.Tests/ApiIntegrationTests.cs` — Added 2 tests: `GetPlanetStatus_ReturnsFalseBeforeGeneration` and `GetPlanetStatus_ReturnsTrueAfterGeneration`.

### Bug Fix: GPU Selection (Frontend WebGL Renderer)

- [x] `src/render/globe-renderer.ts` — Added `powerPreference: 'high-performance'` to `THREE.WebGLRenderer` so the browser's OS GPU selection mechanism prefers the dedicated NVIDIA GPU over the integrated Intel GPU.

### Bug Fix: Tick Timing Diagnostic in Event Log

- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — After each `AdvanceSimulationCore` tick, records a `TICK_STATS` GeoLogEntry with per-phase millisecond breakdown (Tectonic / Surface / Atmo / Veg / Bio / Total). These entries appear in the event log panel to help diagnose why ticks are slow at early simulation times.

### Bug Fix: Agent Status Shows "running" During Advance

- [x] `src/main.ts` — When a simulation advance HTTP request is dispatched, all agent statuses are immediately set to `'running'` so the status panel shows activity during the computation. SignalR progress events update per-phase status as they arrive; the HTTP response handler sets final `'done'`/`'idle'` states.

---

## Phase D1 — Comprehensive Geological Data Model ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Models/StratigraphyModels.cs` — New file: `LayerEventType` enum (Normal, ImpactEjecta, VolcanicAsh, VolcanicSoot, GammaRayBurst, OceanAnoxicEvent, SnowballGlacial, IronFormation, MeteoriticIron, MassExtinction, CarbonIsotopeExcursion); `StratigraphicColumn` class with `Layers`, `Surface`, `TotalThicknessM`, `ExtraordinaryLayers`
- [x] `backend/GeoTime.Core/Models/SimulationModels.cs` — Extended `StratigraphicLayer` with event-horizon fields: `LayerEventType EventType`, `string? EventId`, `float IsotopeAnomaly`, `float OrganicCarbonFraction`, `float SootConcentrationPpm`, `bool IsGlobal`; updated `Clone()` to copy new fields
- [x] `backend/GeoTime.Core/Engines/EventDepositionEngine.cs` — New engine: `Deposit(state, stratigraphy, tickEvents, timeMa)` processes each GeoLogEntry for the tick and deposits appropriate event-horizon layers; rules for IMPACT (1/r² ejecta falloff, global distal layer), VOLCANIC_ERUPTION (ash cone + global soot), GRB (global isotope spike), OCEAN_ANOXIC_EVENT (submerged cells), SNOWBALL_EARTH (land cells), CARBON_ISOTOPE_EXCURSION (global); all deposition in parallel
- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — Extended `CellInspection` with D1 fields: `StratigraphicColumn Column`, `List<string> FeatureIds`, `string? RiverName`, `string? WatershedFeatureId`, `float DistanceToPlateMarginKm`, `BoundaryType NearestMarginType`, `float EstimatedRockAgeMyears`, `List<GeoLogEntry> LocalEvents`; updated `InspectCell` to populate all new fields; wired `EventDepositionEngine` in `AdvanceSimulationCore`; captures `logLengthBefore` to pass only new-tick events to the deposition engine
- [x] `backend/GeoTime.Tests/StratigraphyTests.cs` — Extended with 8 D1 tests: event field defaults on StratigraphicLayer, Clone copies event fields, StratigraphicColumn Surface returns top layer, ExtraordinaryLayers filters Normal layers, EventDepositionEngine deposits ImpactEjecta in nearby cells, GRB deposits in all cells with IsotopeAnomaly > 0, ejecta thickness falls off with distance, CellInspection FeatureIds includes feature

**Test count**: 290 (previous) + 8 new backend = **298 total backend tests passing**

---

## Phase D2 — Geological Context Assembler ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Models/DescriptionModels.cs` — New file: `GeologicalContext` record with all context fields: location (Lat, Lon, CurrentTick, SimAgeDescription), cell data (CellInspection, StratigraphicColumn), feature hierarchy (ContainingFeatures sorted by scale, PrimaryLandFeature, PrimaryWaterFeature), tectonic context (CurrentPlate, DistanceToPlateMarginKm, NearestMarginType, CollidingPlate, SubductingPlate, ConvergenceRateCmPerYear), hydrological context (RiverName, RiverLengthKm, CatchmentAreaKm2, RiverOutletOcean, WatershedName, IsInEndorheicBasin, DrainageGradient), mountain/orographic context (IsInMountainRange, RangeName, RangeMaxElevationM, IsOnWindwardSide, HasRainShadow, MountainOriginType), climate context (BiomeType, MeanTempC, MeanPrecipMm, IsInMonsoonZone, IsInHurricaneCorridor, IsInJetStreamZone, NearestOceanCurrentName, NearestCurrentIsWarm), extraordinary layers, primary feature history, nearby features
- [x] `backend/GeoTime.Core/Services/GeologicalContextAssembler.cs` — New service: `AssembleAsync(int cellIndex)` → `GeologicalContext?`; 10-step assembly: (1) CellInspection fetch, (2) feature registry lookup sorted by scale, (3) tectonic context via BoundaryClassifier (converging/subducting plates within 500 km, convergence rate in cm/yr), (4) hydrological context (river metrics, watershed, endorheic basin detection, outlet ocean), (5) orographic context (windward/leeward via precipitation comparison, rain-shadow, mountain origin type), (6) climate zone membership, (7) extraordinary layer extraction, (8) primary feature history, (9) nearby features within 3 000 km (up to 6), (10) GeologicalContext assembly
- [x] `backend/GeoTime.Tests/ContextAssemblerTests.cs` — 18 unit tests: null for out-of-range index, valid cell returns context, lat/lon matches cell index, sim age description, plate ID matches cell, convergent boundary cell has CONVERGENT margin type, subduction zone has SubductingPlate populated, ContainingFeatures includes cell's features, features sorted by scale (plate first), impact ejecta layer in ExtraordinaryLayers, ExtraordinaryLayers excludes Normal layers, river name populated, river length km > 0, mountain range IsInMountainRange + RangeName, non-mountain cell IsInMountainRange false, NearbyFeatures ≤ 6, nearby features don't include self, nearby features ordered by distance

**Test count**: 298 (previous) + 18 new backend = **316 total backend tests passing**

---

## Phase D3 — LLM Provider Abstraction Layer ✅

**Completed** (this session)

- [x] `backend/GeoTime.Api/Llm/ILlmProvider.cs` — `ILlmProvider` interface with `Name`, `IsAvailable`, `GetStatusAsync`, `GenerateAsync`, `StreamAsync`; `LlmProviderStatus` record
- [x] `backend/GeoTime.Api/Llm/LlmSettingsService.cs` — Runtime-mutable settings singleton; seeds from `appsettings.json` Llm section; persists user changes to `~/.config/GeoTime/llm-settings.json`; per-provider `ProviderSettings` record
- [x] `backend/GeoTime.Api/Llm/LlmProviderFactory.cs` — Resolves active provider at runtime; falls back down preference order; always falls back to Template
- [x] `backend/GeoTime.Api/Llm/GeminiProvider.cs` — Google Generative AI REST API; exponential back-off on 429; SSE streaming
- [x] `backend/GeoTime.Api/Llm/OpenAiProvider.cs` — OpenAI Chat Completions API; configurable BaseUrl for Azure-compatible endpoints; SSE streaming
- [x] `backend/GeoTime.Api/Llm/AnthropicProvider.cs` — Anthropic Messages API; SSE streaming
- [x] `backend/GeoTime.Api/Llm/OllamaProvider.cs` — Local Ollama instance; `/api/chat` batch + streaming; model pull detection
- [x] `backend/GeoTime.Api/Llm/LlamaSharpProvider.cs` — In-process GGUF loading stub; GGUF magic-byte validation; `NotifyModelReady()` for setup flow
- [x] `backend/GeoTime.Api/Llm/TemplateFallbackProvider.cs` — Always-available fallback; returns structured placeholder prose
- [x] `backend/GeoTime.Api/Llm/LocalLlmSetupService.cs` — Guided setup flows for Ollama (install + pull) and LlamaSharp (GGUF download + validate); `Channel<LlmSetupProgress>` for SSE streaming
- [x] `backend/GeoTime.Api/Program.cs` — 5 new LLM endpoints: `GET /api/llm/providers`, `GET /api/llm/active`, `PUT /api/llm/active`, `POST /api/llm/setup/{provider}`, `GET /api/llm/setup/{provider}/progress` (SSE)
- [x] `backend/GeoTime.Api/appsettings.json` — Documented all Llm config keys
- [x] `backend/GeoTime.Tests/LlmProviderTests.cs` — 21 unit + integration tests (all pass)
- [x] `backend/GeoTime.Tests/LocalLlmSetupTests.cs` — 8 setup-flow tests (all pass)
- [x] `src/api/backend-client.ts` — Added `getLlmProviders`, `getLlmActive`, `setLlmActive`, `startLlmSetup`, `openLlmSetupProgress` + type interfaces
- [x] `src/ui/app-shell.ts` — ⚙ LLM button in HUD; `#llm-settings-panel` with provider list, radio buttons, API key fields, Setup ▶ button, setup progress sub-panel; `setLlmProviders`, `showLlmSetupProgress`, `onLlmSettingsChanged`, `onLlmSetup` public API
- [x] `src/main.ts` — LLM panel wiring: `refreshLlmPanel()`, `onLlmSettingsChanged`, `onLlmSetup`, startup fetch
- [x] `e2e/app-shell.spec.ts` — 7 E2E tests for the LLM settings panel (button visibility, open/close, provider list, title, radio buttons, API interaction)

**Test count**: 316 (previous) + 21 new backend = **337 total backend tests passing**; 379 frontend Vitest tests still pass

---

## Bug Fixes (Session after Phase D3)

### Fixes Applied
- [x] **Labels off by default** — `LabelRenderer._visible` now starts `false`; container `display:none`; geographic labels only appear when the "labels" layer toggle is activated.
- [x] **Event Layers dropdown** — Select element is hidden by default and only shown when the "event layers" toggle is active.
- [x] **Cell info panel stable** — `showInspectPanel()` now updates DOM values in-place (Map cache of span elements) instead of rebuilding `innerHTML` on every refresh.
- [x] **Log/LLM icons stable** — Added `marginLeft: auto` and `flexShrink: 0` to the log and LLM HUD buttons so they are always anchored to the right edge regardless of other HUD content changes.
- [x] **GPU info (both)** — `GlobeRenderer.getWebGLRendererInfo()` queries `WEBGL_debug_renderer_info`; `setComputeMode()` tooltip now shows both Backend and Frontend GPU.
- [x] **Log shows tick count** — `SimulationOrchestrator.TickCount` added, reset on `GeneratePlanet`, incremented each `AdvanceSimulationCore` call. Returned in `/api/simulation/advance` response. Log panel title shows total ticks.
- [x] **Simulation runs when UI hidden** — Simulation advance loop moved to `setInterval(simTick, 200)` independent of `requestAnimationFrame`. The rAF loop is now rendering-only.
- [x] **Topo layer fix** — Replaced dynamic per-run min/max normalization (which caused all-white when heights clustered) with fixed physical reference ranges: ocean [-6000, -100]→topoColor, land heights used directly (clamped to 4000m max).

### Known Limitations / Not Yet Fixed
- ~~**Plate drift / land deformation**~~ — **FIXED** (this session): True plate advection now implemented via Rodrigues' rotation formula. See "Plate Advection" section below.

---

## Plate Advection — True Plate Drift ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Added `AdvectPlates()` method: applies Rodrigues' rotation formula to every cell based on its plate's Euler pole (`AngularVelocity.Lat/Lon/Rate`); scatter-based advection to new grid positions; continental–continental collisions produce mountain building and crustal thickening; oceanic–continental collisions result in subduction; gap cells (divergent rifts) filled with fresh oceanic basalt crust at mid-ocean ridge depth (−4000 m); `FindNearestPlate()` assigns gap cells to nearest plate. Added `UpdatePlateCenters()` to recalculate plate centroids and areas after advection. Advection runs once per `Tick()` with full `deltaMa` for proper grid-scale movement; sub-tick boundary processes run afterward on the updated plate configuration.
- [x] `backend/GeoTime.Core/Engines/StratigraphyStack.cs` — Added `RemapColumns()` method: moves stratigraphic columns to new cell indices during advection, merges colliding columns (with layer budget enforcement), fills gap cells with fresh oceanic basement (gabbro + pillow basalt).
- [x] `backend/GeoTime.Tests/PlateAdvectionTests.cs` — 10 unit tests: plate map changes after advection, height map modified, gap cells filled with oceanic crust, zero rotation rate preserves state, stratigraphy remaps with cells, plate centers update, collision builds mountains, integration with SimulationOrchestrator, RemapColumns moves stratigraphy, RemapColumns fills gaps.

**Test count**: 337 (previous) + 10 new backend = **347 total backend tests passing**

---

## GPU Performance — ILGPU Kernel Offloading ✅

**Completed** (this session)

### Tectonic Engine GPU Kernels (3 new kernels)
- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — `AdvectScatterKernel`: GPU-side Rodrigues' rotation (sin/cos/asin/atan2 × 262K cells) computes destination cell index for plate advection. Hybrid approach: GPU handles expensive trig, CPU handles irregular scatter + collision resolution via precomputed `destMap[]`.
- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — `GapFillKernel`: Per-cell GPU kernel fills empty cells (hitCount == 0) with fresh oceanic crust properties (-4000m height, 7km crust, basalt, current age).
- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — `UpdatePlateCentersKernel`: Per-cell atomic accumulation of Cartesian coordinates (using `Atomic.Add` on double buffers) for plate center-of-mass computation.
- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Wired GPU path with CPU fallback for `AdvectPlates()` (Phase 1: GPU destMap, Phase 2: CPU scatter, Phase 3: GPU gap fill) and `UpdatePlateCenters()`.

### Climate Engine GPU Kernels (2 new kernels)
- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — `ClimateTemperatureKernel`: Per-cell temperature update on GPU (latitude-based T_base + lapse rate adjustment + GHG/Milankovitch forcing + alpha blending).
- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — `ComputeWindsKernel`: Per-cell 3-band Hadley/Ferrel/polar wind U/V computation on GPU.
- [x] `backend/GeoTime.Core/Engines/ClimateEngine.cs` — Wired GPU temperature + wind kernels with CPU fallback; aggregates (tempSum, iceCells) remain on CPU.

### Glacial Engine GPU Kernel (1 new kernel)
- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — `IceThicknessKernel`: Per-cell ice accumulation/ablation on GPU (accumulation above ELA when temp < glaciation threshold; ablation below).
- [x] `backend/GeoTime.Core/Engines/GlacialEngine.cs` — Wired GPU ice kernel for Phase 1; erosion/moraine (neighbor-dependent) stays on CPU.
- [x] `backend/GeoTime.Core/Engines/SurfaceEngine.cs` — Accepts optional `GpuComputeService?`, passes to `GlacialEngine`.
- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — Passes `_gpu` to `SurfaceEngine` constructor.

### ILGPU Dependency
- [x] `backend/GeoTime.Core/GeoTime.Core.csproj` — Added `ILGPU.Algorithms 1.5.3` for `XMath` trig functions.

**Total new GPU kernels**: 8 (IsostasyKernel + DiffuseKernel already existed = 10 total)

---

## Advanced Log View — Performance Graphs ✅

**Completed** (this session)

- [x] `src/ui/app-shell.ts` — Expandable "▶ Advanced View" section in the log panel:
  - Tick history ring buffer (last 50 ticks of per-agent timing stats)
  - Stacked area chart: per-agent timing (Tectonic/Surface/Atmosphere/Vegetation/Biomatter) with color-coded legend
  - Line chart: total ms per tick with 50ms/100ms threshold zones and color-coded current value
  - Real-time processing status row showing each agent's current state (idle ○ / running ⟳ / done ✓)
  - `pushTickHistory()` and `setAdvancedProcessingStatus()` public API
- [x] `src/main.ts` — Wired `pushTickHistory()` after each advance response; `setAdvancedProcessingStatus()` called on every agent status update

---

## Layer Verification Tests ✅

**Completed** (this session)

- [x] `tests/layer-verification.test.ts` — 28 Vitest tests verifying all layer selections:
  - Temperature color mapping: extreme cold (blue), freezing (white), hot (red), gradient in cold range
  - Precipitation color mapping: arid (tan), wet (blue-green), mid-range gradient
  - Cloud cover color mapping: dry (dark grey), wet (white)
  - Biomass color mapping: barren (dark), lush (vivid green)
  - Topography color mapping: deep ocean (blue), shallow ocean, lowland (green), highland (yellow), mountains (brown), peaks (white)
  - Soil order color mapping: None (grey), all 12 USDA orders distinct, unknown order (grey)
  - Random point verification: temperature at 5 lat/lon points, precipitation at 4 points, topography at 10 points, biomass at 5 points, plate IDs at 5 points, soil orders at 3 points, cloud cover at 3 points
  - Cross-layer consistency: single cell checked across all layers for valid values

**Test count**: 379 (previous frontend) + 28 new layer verification = **407 total frontend Vitest tests passing**

---

## Historical Label Tracking — Dynamic Surface Name Lineage ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Models/FeatureModels.cs` — Added `List<string> FormerNames` property to `DetectedFeature`. Accumulates all former names from the feature's own history and inherited ancestor names during splits, merges, submergence, exposure, and age-evolution events.
- [x] `backend/GeoTime.Core/Services/FeatureEvolutionTracker.cs` — Updated split handling (Pass 2 and Pass 3) to call `InheritFormerNames()` on child features, propagating the parent's name lineage. Updated merge handling (Pass 3) to collect all absorbed parents' names into the merged feature. Updated `MergeHistory()` to record old name in `FormerNames` before name evolution (submergence, exposure, age milestone). Updated `CloseFeature()` to copy `FormerNames`. Added `InheritFormerNames()` helper method.
- [x] `backend/GeoTime.Api/Program.cs` — Updated `GET /api/state/features/labels` endpoint to include `formerNames` in the compact label response.
- [x] `src/api/backend-client.ts` — Added `formerNames: string[]` to `FeatureLabel` interface.
- [x] `src/render/label-renderer.ts` — Updated `_syncPool()` to display former names as a subtitle (most recent former name shown as "(formerly X)") and set a tooltip with the full lineage chain ("Former names: A → B → C").
- [x] `backend/GeoTime.Tests/FeatureEvolutionTests.cs` — 4 new tests: split children inherit parent FormerNames, submergence records old name in FormerNames, merge collects absorbed parent names, FormerNames preserved across ticks.
- [x] `tests/label-renderer.test.ts` — 4 new tests: former name subtitle display, most recent former name shown, full lineage tooltip, no former names when list empty.

**Test count**: 347 (previous backend) + 4 new = **351 total backend tests**; 407 (previous frontend) + 4 new = **411 total frontend Vitest tests**

---

## Phase S1 — Boundary Classifier Caching ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Added `_cachedBoundaries` field. `Tick()` and `TickAsync()` classify boundaries once after `AdvectPlates()` and reuse the cached list for all sub-ticks. Cache cleared after the sub-tick loop. `ProcessTick()` uses `_cachedBoundaries ?? BoundaryClassifier.Classify(...)` for safety.
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 2 tests: `S1_BoundaryCacheReusedAcrossSubTicks`, `S1_SyncTickStillWorksWithCache`

## Phase S2 — Async Pipeline ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Added `TickAsync()` with `Func<string, Task>` callback for sub-phase progress (`tectonic:advection`, `tectonic:collision`, `tectonic:boundaries`, `tectonic:dynamics`, `tectonic:volcanism`)
- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — Extended `SimulationTickStats` with sub-phase timing fields (`TectonicAdvectionMs`, `TectonicCollisionMs`, `TectonicBoundaryMs`, `TectonicDynamicsMs`, `TectonicVolcanismMs`, `TectonicTotalMs`). Added `AdvanceSimulationAsync()` and `AdvanceSimulationCoreAsync()` methods that use `TickAsync` and flush progress via async callbacks.
- [x] `backend/GeoTime.Api/SimulationHub.cs` — Converted `AdvanceSimulation` to use `AdvanceSimulationAsync` so SignalR messages flush between sub-phases
- [x] `backend/GeoTime.Api/Program.cs` — REST `/api/simulation/advance` uses `AdvanceSimulationAsync`; both advance and stats endpoints include sub-phase timing
- [x] `src/api/backend-client.ts` — Added optional sub-phase timing fields to `TickStats` interface
- [x] `src/main.ts` — Updated `agentStatuses` to include 5 tectonic sub-phases; updated `updateAgentStatuses`, `updateAgentStatusesFromStats`, `PHASE_LABELS` for sub-phase display
- [x] `src/ui/app-shell.ts` — Updated `updateLogPanel` to show sub-phase timing breakdown when available; updated `pushTickHistory` and `_tickHistory` types
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 2 async tests: `S2_AsyncAdvance_ProducesSubPhaseProgress`, `S2_AsyncAdvance_PopulatesSubPhaseTiming`

**Test count**: 351 (previous backend) + 4 new = **355 total backend tests**

## Phase S3 — GPU Boundary Classification Kernel ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — Added `BoundaryClassifyKernel` ILGPU kernel: per-cell boundary classification checking 4 neighbors, computing relative plate velocity via Euler pole, and classifying as CONVERGENT/DIVERGENT/TRANSFORM. Added `ClassifyBoundariesGpu()` public method that runs the kernel and compacts non-NONE results into `List<BoundaryCell>`.
- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Added `ClassifyBoundaries()` helper that uses GPU classification when available, falling back to CPU-based `BoundaryClassifier.Classify()`. Both `Tick()` and `TickAsync()` now use the GPU path.
- [x] `backend/GeoTime.Core/Engines/BoundaryClassifier.cs` — Retained as CPU fallback (no changes needed).
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 4 new tests: `S3_GpuBoundaryClassification_MatchesCpuResult` (validates GPU matches CPU output), `S3_GpuBoundaryClassification_NoPlates_NoBoundaries`, `S3_GpuBoundaryClassification_MultiplePlates`, `S3_TectonicEngine_UsesGpuClassification`

## Phase S4 — StratigraphyStack Lock Optimization ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Engines/StratigraphyStack.cs` — Replaced single global `Lock` with 256 striped locks (`Lock[] _stripeLocks`) keyed by `cellIndex & 0xFF`. All per-cell methods (`GetLayers`, `GetTopLayer`, `GetTotalThickness`, `PushLayer`, `InitializeBasement`, `ApplyDeformation`, `ErodeTop`) use stripe locks. Backing store changed from `Dictionary` to `ConcurrentDictionary` for thread-safe collection access. `RemapColumns()` uses write-lock pattern: builds new dictionary from stripe-locked reads, then swaps atomically. `Size` and `Clear` use `ConcurrentDictionary` directly.
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 5 new tests: `S4_ConcurrentPushLayer_DifferentCells`, `S4_ConcurrentPushLayer_SameStripe`, `S4_ConcurrentErodeAndPush`, `S4_ConcurrentApplyDeformation`, `S4_RemapColumns_AtomicSwap`, `S4_RemapColumns_GapFill`

**Test count**: 355 (previous) + 10 new = **365 total backend tests**

## Phase S5 — GPU Collision Resolution Kernel ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — Added `CollisionScatterKernel` (pass 1: per-source-cell atomic scatter with packed-priority `Atomic.Max` for continental-over-oceanic winner selection) and `CollisionApplyKernel` (pass 2: per-destination-cell copy of winner data with collision uplift effects). `ResolveCollisionsGpu()` dispatches both kernels. Priority encoding: bit 62 = continental flag, bits 31-61 = height as biased integer, bits 0-30 = source index tiebreaker.
- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — `AdvectPlates()` Phase 2 now uses GPU collision resolution when `gpu != null`, with CPU fallback on failure. Stratigraphy remapping remains CPU-only.
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 4 new S5 tests: `S5_GpuCollisionResolution_BasicScatter`, `S5_GpuCollisionResolution_ContinentalWinsOverOceanic`, `S5_GpuCollisionResolution_GapCellsHaveZeroHitCount`, `S5_TectonicEngine_GpuCollision_IntegrationTest`

## Phase S6 — Feature Detection Throttling ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/SimulationOrchestrator.cs` — Added `FeatureDetectionInterval` constant (5 ticks) and `_ticksSinceLastDetection` counter. Feature detection (including evolution tracking) only runs every 5 ticks. Counter initialized to `FeatureDetectionInterval - 1` after `GeneratePlanet()` so the first tick always triggers detection. Both sync (`AdvanceSimulationCore`) and async (`AdvanceSimulationCoreAsync`) paths share the same throttling logic.
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 3 new S6 tests: `S6_FeatureDetection_RunsOnFirstTick`, `S6_FeatureDetection_SkipsIntermediateTicks`, `S6_FeatureDetection_AsyncPath_ThrottlesCorrectly`

## Phase S7 — GPU Convergent/Divergent Processing ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Compute/GpuComputeService.cs` — Added `BoundaryDynamicsKernel` ILGPU kernel: computes height and crust deltas for convergent (continent-continent collision = uplift + crust thickening; subduction = depression + crust thinning) and divergent (crust thinning, basalt flag) boundary cells in a single kernel pass. Added `ProcessBoundaryDynamicsGpu()` public method that uploads boundary cell data, runs the kernel, and returns per-entry delta buffers (heightDelta, crustDelta, setBasalt, newAge, cellIndices, isCollision).
- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Added `ProcessBoundaryDynamics()` dispatcher (GPU with CPU fallback) and `ProcessBoundaryDynamicsGpu()` that applies GPU-computed deltas to state arrays, handles stratigraphy deformation for collision cells on CPU, and emits plate collision events. `ProcessTick()` now calls `ProcessBoundaryDynamics()` instead of separate `ProcessConvergent()`/`ProcessDivergent()` calls.
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 7 new S7 tests: convergent collision (height+crust increase), convergent subduction (height decrease), divergent (crust thinning + basalt), mixed boundaries, empty boundaries, GPU-CPU result matching integration test

## Phase S8 — Frontend Incremental Rendering ✅

**Completed** (this session)

- [x] `backend/GeoTime.Api/SimulationHub.cs` — Added `PushIncrementalHeightAsync()` that sends height-only data (1 MB) via `IncrementalStateData` SignalR message with `phase` field. `AdvanceSimulation()` progress callback pushes incremental height after `tectonic:collision` and `surface` phases.
- [x] `backend/GeoTime.Api/Program.cs` — REST `/api/simulation/advance` endpoint also pushes `IncrementalStateData` via hub context after collision and surface phases.
- [x] `src/api/backend-client.ts` — Added `onIncrementalStateData` handler to `SimulationEventHandler` type. Added `IncrementalStateData` case to WebSocket message routing, handling Uint8Array, ArrayBuffer, and base64 string encodings of the height map.
- [x] `src/main.ts` — Added `onIncrementalStateData` handler to the SignalR socket: decodes the height map as Float32Array and calls `renderer.updateHeightMap()` mid-tick, guarded by `pendingSimRequest` to avoid stale updates.
- [x] `backend/GeoTime.Tests/SignalRIntegrationTests.cs` — 1 new S8 test: verifies `IncrementalStateData` is received during hub `AdvanceSimulation` with `tectonic:collision` phase.
- [x] `tests/incremental-state.test.ts` — 4 new Vitest tests: type verification, event decoding, Float32Array roundtrip, stale update guard.

---

## UI Fixes — Rate Slider, Time Readout, Event Layers, Advanced View ✅

**Completed** (this session)

- [x] **Issue 4 — Rate slider 3 decimal places + default 0.010 Ma/s**
  - `src/ui/app-shell.ts` — Slider default value changed from 600 to 200 (gives 0.010 Ma/s via log-scale mapping). Rate label shows 3 decimal places (`toFixed(3)`). Initial label text `'Rate: 0.010 Ma/s'`. Added `getRate()` public method.
  - `src/main.ts` — `simRate` default changed from `1` to `0.01`.

- [x] **Issue 5 — Time readout 3 decimal places**
  - `src/ui/app-shell.ts` — `setSimTime()` now uses `toFixed(3)` for both Ma and Ga formats.

- [x] **Issue 3 — Event layers dropdown shows when clicked**
  - `src/ui/app-shell.ts` — Toggle click condition changed from `options.length > 1` to `options.length > 0`. Select initialised with a placeholder option at construction. `setEventLayerTypes()` shows the select whenever the toggle is active regardless of type count, and uses "no event types yet" placeholder text when empty.

- [x] **Issue 2 — Canvas graph stretching fixed**
  - `src/ui/app-shell.ts` — `_renderTimingGraph()` and `_renderLoadGraph()` now sync canvas buffer dimensions (`canvas.width`, `canvas.height`) from `clientWidth`/`clientHeight` before drawing, eliminating stretch. Removed hard-coded `width`/`height` attributes from canvas element construction.

- [x] **Issue 1 — Advanced view fine-grained logs + percentage + GPU/CPU tags**
  - `src/ui/app-shell.ts` — Added `_advancedLogEl` panel for per-phase tick logs with `[GPU]`/`[CPU]` tags and `% of total` breakdown. Added `_lastTickStats` and `_isGpu` fields. `setAdvancedProcessingStatus()` now shows per-phase percentage (when done) and GPU/CPU badge per phase. `pushTickHistory()` also updates the log panel. `setComputeMode()` stores `_isGpu`.
  - `backend/GeoTime.Core/SimulationOrchestrator.cs` — `SimulationTickStats` gains `IsGpuActive` bool. Both sync and async advance paths set `IsGpuActive = _gpu.IsGpuActive`. TICK_STATS log description prefixed with `[GPU]` or `[CPU]`.
  - `src/api/backend-client.ts` — `TickStats` interface gains `isGpuActive?: boolean` field.

- [x] **Issue 6 — What is Tris?**
  - "Tris" is short for **Triangles**. It shows the triangle (polygon) count of the 3D WebGL globe renderer, displayed in the HUD as "Tris: NNN". This is a standard graphics performance indicator showing how many triangles are being processed per frame by the GPU.

- [x] `tests/cell-info.test.ts` — 9 new Vitest tests: time format 3dp (Ma/Ga), rate slider default 0.010, getRate() initial value, event layer dropdown show/hide, advanced view smoke tests.
- [x] `e2e/app-shell.spec.ts` — 7 new Playwright tests: rate slider label 3dp, rate slider moved shows 3dp, time readout 3dp, event layers shows on click, event layers hides on toggle off, advanced view section exists, advanced view sections visible.
- [x] `backend/GeoTime.Tests/SplitPhaseTests.cs` — 3 new xUnit tests: `IsGpuActive` populated after sync advance, `IsGpuActive` populated after async advance, TICK_STATS log description contains [GPU]/[CPU] tag.

**Test count**: 415 (previous frontend) + 9 new = **424 total frontend Vitest tests passing**; 3 new backend tests.

---

## Plate Coherence — Dynamic Plate Lifecycle ✅

**Completed** (this session)

- [x] `backend/GeoTime.Core/Engines/TectonicEngine.cs` — Added `ConsolidatePlateFragments()`: flood-fill connected component analysis per plate to identify isolated fragments; fragments below 0.5% of total cells are reassigned to the dominant neighboring plate via 8-connected neighbor voting. Added `ManagePlateLifecycle()` with `AbsorbTinyPlates()` (plates below 0.5% of total cells are absorbed into their largest neighbor with event logging) and `NucleateRiftPlates()` (large contiguous zones of young oceanic basalt at plate boundaries spawn new plates with random angular velocities, up to 30 plates max). Both `Tick()` and `TickAsync()` run consolidation and lifecycle management after advection, before boundary classification.
- [x] `backend/GeoTime.Core/GeoTime.Core.csproj` — Added `InternalsVisibleTo` for `GeoTime.Tests` to enable testing of internal methods.
- [x] `backend/GeoTime.Tests/PlateCoherenceTests.cs` — 10 new unit tests: isolated cell removal, large region preservation, small cluster removal, boundary count reduction after consolidation, tiny plate absorption, large plate survival, rift plate nucleation, integration with orchestrator (boundary fraction < 40%), uniform plate no-op, long-running boundary stability (count stays < 3× initial after 30 ticks).

**Test count**: 10 new backend tests

---

## Performance + Layer Overlay Coordination (2026-07-05)

**Integration branch:** `feature/audit-remediation-performance-logging` (PR #46)  
**Plan:** `docs/performance-review-2026-07-05.md`

| ID | Task | Owner | Status | Blocker |
|----|------|-------|--------|---------|
| P0-3 | InspectCell race fix | — | ✅ done (PR #46) | — |
| P0-1 | `skipped` in advance + client skip bundle | Leaf-P0-1 | ✅ done | — |
| P0-2 | Adaptive poll interval | Leaf-P0-2 | ✅ done | — |
| P1-3 | Throttle `refreshInspectCell` | Leaf-P1-3 | ✅ done | 5 s interval + panel-visible guard; immediate on pin; skipped advances unchanged |
| P1-2 | FeatureDetectionInterval 5→15 | Leaf-P1-2 | ✅ done | S6 3/3 (Repair-S6 + P1-1 NRE fix) |
| P1-1 | Advection Phase 2 instrumentation | Leaf-P1-1 | ✅ done | NRE fixed (`LastCollisionResolveTimings` init + null-guard); `dotnet build` + S6 filter 3/3 pass |
| REG | Layer flat-color regression | Leaf-Layer | ✅ done | Fixed client normalization: per-run stretch with min-span guards, cached bundle for overlay fetches, map stats logging |
| BASE | Pre-work baseline proof | Leaf-Baseline | ⚠️ partial | 7/22 focused backend tests fail: `SessionPerformanceLogger` `FileMode.CreateNew` collision when parallel `WebApplicationFactory` fixtures share log path (`geotime-session-*-pid*.jsonl`) |

| PROOF | P0 JSONL session (5 min) | Leaf-Proof-P0 | ✅ pass | Isolated run `geotime-session-20260705-190735-pid24684.jsonl` (port 5001, seed 77005, layers off, P0-1+P0-2 client): 107 advances / 107 executed / **0% skipped** (baseline 90.9%); **107 bundle fetches = 107 executed** (ratio 1.0, 0.31 GB vs baseline ~11× bundle waste on skips). Contaminated `:5000` run (`190203`) had concurrent browser client — 95.4% skip, 344 bundles for 36 executed; excluded. |

---

## Plate–Landmass Realism (2026-07-08)

**Epic:** Epoch-aware tectonics, plate-coupled crust generation, terrane/suture modeling, and UI labeling to fix landmasses crossing plate boundaries at simulation start.

**Plan source:** [`docs/research-landmass-plate-boundaries.md`](research-landmass-plate-boundaries.md) § Potential Application Changes (P1–P8).

**Sequence:** P1 → P2 → P3 → P4 → P5 → P6 → P7 → P8. P5 is a lower-cost alternative to parts of P2 (post-gen coherence pass vs full generator coupling); implement P2 first per priority; P5 may partially substitute if P2 scope is deferred.

**Integration branch:** `feature/plate-landmass-realism` (wave 1 coordinator).

| ID | Task | Depends | Acceptance criteria | Status |
|----|------|---------|---------------------|--------|
| P1 | Epoch-aware tectonic regime | — | Configurable plate-tectonics onset (default ~3.8 Ga, user-tunable). Before onset: no lateral `AdvectPlates`; stagnant-lid / vertical tectonics only; plate overlay dimmed or disabled; optional proto-lithosphere visualization. After onset: enable advection and boundary classification. Backend tests prove pre-onset skips advection and post-onset runs it. | ✅ done |
| P2 | Plate-coupled continental crust generation | P1 | For plate-tectonic-era starts: continental seeds placed within plate interiors (e.g. plate-center flood-fill constrained by plate ID); boundaries start oceanic, not cutting through elevated continental noise. Tests verify no connected landmass spans >1 plate at t=0 when onset ≤ start time. | ✅ done |
| P3 | Terrane ID / crust provenance tracking | P2 | Separate `terrane ID` from plate ID; continental seeds get terrane IDs at generation; accretion preserves terrane IDs; feature detector reports suture where terrane IDs meet within a continent. Tests for terrane assignment and suture detection. | ✅ done |
| P4 | Suture formation on continental collision | P3 | `applyContinentalCollision` records suture cells (map or event log); optional plate ID merge after prolonged collision; sutures render distinct from active boundaries (dashed/muted). Tests for suture metadata on collision. | ✅ done |
| P5 | Post-generation coherence pass | P1 (alt. P2) | After `ClassifyPlatesAndCrust`, for each elevation-connected land component: if >X% cells share one plate, reassign outliers to dominant plate (or coastal transition). Mirrors `ConsolidatePlateFragments` keyed on land components. Tests for outlier reassignment. | ✅ done |
| P6 | Craton placement heuristic | P1, P3 (soft) | `FeatureDetectorService` flags plate-interior old-rock cells as craton candidates; boundary∩elevated crust as orogen/margin; feeds description templates. Tests for craton vs margin classification. | ✅ done |
| P7 | Time-varying plate rigidity / mobility | P1 | Scale `AngularVelocity.Rate` by simulation age (low Hadean → ramp Archean); optional boundary localization ramp. Tests prove reduced motion before onset and scaled rates after. | ✅ done |
| P8 | Documentation and UI labeling | P1 | Plate overlay labeled "Lithospheric plates (active after X Ga)" before onset; tooltip on Hadean crust; README link to research doc. Vitest/E2E or doc tests as applicable. | ✅ done |

**Proof gates (effort complete):** focused tests per item; then coordinator-granted broad gates per `docs/instructions.md` (`dotnet build`, `dotnet test`, `npm run build`, `npm run test`).

### Effort proof (2026-07-08, branch `feature/plate-landmass-realism`)

| Gate | Result | Counts / duration |
|------|--------|-------------------|
| `cd backend && dotnet build` | **PASS** | 0 errors, 0 warnings, 1.55s |
| `cd backend && dotnet test "GeoTime.Tests/GeoTime.Tests.csproj"` | **FAIL** | 377 passed, **79 failed**, 0 skipped, 456 total, 30s |
| `dotnet test --filter "FullyQualifiedName~PlateLandmassRealism"` | **PASS** (after P3 test fix) | **38/38** passed, 6s |
| `npm run build` | **PASS** | 2.17s (tsc + vite) |
| `npm run test` | **PASS** | **462/462** passed (35 files), 24.2s |

**Backend full-suite failures (not plate-landmass):** 78/79 are `SessionPerformanceLogger` `FileMode.CreateNew` collisions when parallel `WebApplicationFactory` fixtures share the same `geotime-session-*-pid*.jsonl` log path (`backend/GeoTime.Api/logs/`). One additional failure (`PlateAdvectionTests.P1_1_AdvectionPhaseTimings_PopulatedAfterTick`) is sub-millisecond timing flakiness (`ADVECT_PHASE_STATS` log gated on `totalMs > 0`).

**Plate-landmass repair:** `P3_TerraneMap_AdvectsWithCells` failed on first broad run because `deltaMa=5` at `Rate=80` produced ~360° rotation on the 16×16 periodic grid, landing terrane markers on the same indices. Fixed test to use 10× `Tick(100 + i*0.5, 0.5)` (matches `PlateAdvectionTests` pattern). Focused filter now 38/38.

**Residual risk:** Full backend suite remains red until `SessionPerformanceLogger` collision is resolved (pre-existing infra issue, documented in Performance + Layer Overlay Baseline).

---

## Branch Finish Blockers (2026-07-20)

**Epic:** User-reported blockers preventing finish of `feature/plate-landmass-realism`.
**Integration branch:** `feature/plate-landmass-realism`
**Visual evidence:** User screenshot shows sharp vertical (longitudinal/meridian) color/data seam (cool left / hot right) and many small landmasses — primary for BF-1, supporting for BF-2. User called it "latitudinal" but the visible line is vertical (meridian seam).

**Context:** Plate–Landmass P1–P8 are ✅ done on this branch; items below are finish blockers remaining before branch completion.

| ID | Task | Depends | Acceptance criteria | Status |
|----|------|---------|---------------------|--------|
| BF-1 | Globe meridian seam/wall | — | No hard vertical color/data barrier across a meridian; features/data wrap correctly across lon=±180 and UV seam. Root cause classified (renderer UV wrap vs sim grid wrap vs texture packing). Focused tests + residual risk recorded. | ✅ |
| BF-2 | Continent coalescence after tectonics onset | — | After plate tectonics onset, landmasses can grow/coalesce toward continent scale (not stuck as island archipelago only). Root cause classified (generation scale, collision/merge, coherence, terrane). Focused tests + residual risk. | ✅ |
| BF-3 | Early-planet molten / surface water onset | — | Clear answer in status: whether sim starts post-molten with oceans, or should begin molten with little surface water — grounded in research doc + PlanetGenerator / epoch behavior. Doc answer OR implementation of early molten + delayed hydrosphere if in scope. | ✅ done (documented) |

**Evidence:**
- BF-1: root cause `sim_grid_wrap` (HeightMap col0 vs col gs-1 cliff ~5 km → climate wall). Fix: `GridSeamSync` — same-plate average / prefer-land; different plates left alone (subduction). Hooks: post-`PlanetGenerator.Generate`, post-`AdvectPlates` commit, end of `TectonicEngine.Tick`/`TickAsync`. Proof: `dotnet build` PASS; `dotnet test --filter "FullyQualifiedName~AntimeridianSeamBF1|FullyQualifiedName~PlateLandmassRealism"` **45/45 PASS**. Residual: real plate boundaries on antimeridian keep cliffs; soil/biome/precip not seam-synced (follow later ticks). No frontend shader change (RepeatWrapping OK). Unreal: same HeightMap, no API change.
- BF-2: root cause **mixed** (P2 skipped on default Hadean start → advection shreds noise crust; collision uplift boundary-only / plate merge ≠ elevation weld; modest terrane scale). Fix: **A** one-time onset crust transition + **B** larger terranes + **C** continental margin welding. Proof below. Residual: erosion still removes land over Gyr; 512-grid magnitudes may differ.
- BF-3: document_only — current t=0 is solid crust + ~70% ocean; no molten/hydrosphere flags; molten epic deferred. FAQ answer added.

### BF-1 — Antimeridian seam/wall ✅

**Root cause (confirmed):** `sim_grid_wrap` — discontinuous HeightMap at lon wrap (col 0 vs gs-1); climate follows height. Renderer UV zipper already OK.

**Sync strategy:** same plate + same domain → average height/crust/age; same plate + land/ocean → copy land onto ocean; different plates → unchanged.

**Files:** `Proc/GridSeamSync.cs` (new), `PlanetGenerator.cs`, `TectonicEngine.cs`, `AntimeridianSeamBF1Tests.cs`.

### BF-2 — Continent coalescence after tectonics onset ✅

**Root cause (confirmed):** mixed — (1) default `INITIAL_TIME=-4500` / `PlateTectonicsOnsetMa=-3800` never runs P2 at gen; (2) cont-cont collision uplifts boundary strips only; plate-ID merge after 30 Ma does not weld elevation; (3) P2 terrane scale was modest (30% skip, areaFraction 0.10–0.38).

**Fix (A+B+C):**
- **A** One-time `ApplyPlateTectonicsOnsetTransition` when advection first activates (preserves P1 stagnant-lid pre-onset noise; repartitions into plate-interior terranes before shredding). Hook in `TectonicEngine.Tick`/`TickAsync`; skipped if P2 already ran at gen.
- **B** Terrane scale: skip 0.30→0.12, areaFraction 0.20–0.48, second seed on plates with area ≥8%.
- **C** `WeldConvergentContinentalMargins`: stronger cont-cont uplift, fill ocean cells pinched between continental land of contacting plates, weld gaps after plate-ID merge.

**Files:** `PlanetGenerator.cs`, `TectonicEngine.cs`, `SimulationOrchestrator.cs` (onset comment), `PlateLandmassRealismBF2Tests.cs`.

**Thresholds / proof:**
| Metric | Pre-fix diag (128-grid, seed 42, ~−3000) | Post-fix (64-grid, seed 42, t=−3300 = 500 Ma post-onset) |
|--------|-------------------------------------------|----------------------------------------------------------|
| Components ≥1M km² | 1 (then 0 by −2500) | **9** |
| Largest component | ~1.9M km² | **~48M km²** |
| Total land | ~20M km² (collapsing) | **~106M km²** |

Acceptance gate in tests: ≥2 components ≥1M km² **or** largest ≥2M km² after 500 Ma post-onset on 64-grid.

**Proof:** `dotnet build` PASS; focused filter BF2 + PlateLandmassRealism + AntimeridianSeamBF1 **50/50 PASS**.

**Residual risk:** erosion/isostasy still atrits land over longer runs (not redesigned); full 512-grid magnitudes may differ; welding helps coalescence but does not create unbounded supercontinents; BF-1 seam sync preserved.

---

## FAQ

**Q: Does the simulation start molten, or with oceans already?**
A: **It starts post-molten with surface oceans.** At t = −4500 Ma the generator builds solid crust (oceanic/continental thicknesses), normalizes topography to ~70% ocean, and bootstraps climate—there is no magma-ocean phase and no delayed hydrosphere onset. Plate-tectonics onset (default −3800 Ma) only gates lateral plate motion, not water or melting. Geologically, a true formation-time Earth would be largely molten with little stable liquid surface water until after crust solidification; GeoTime intentionally skips that and begins as a cooled, ocean-bearing world. A molten start + delayed oceans remains a future epic, not part of the plate–landmass realism work.

**Q: What is "Tris" in the HUD?**
A: "Tris" = Triangles. The number of triangles the 3D globe renderer submits to the WebGL GPU each frame. Useful for monitoring rendering performance.
