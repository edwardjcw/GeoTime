// The drawn surface: the simulated height map with finer terrain added between its cells. The
// functions marked "twin" must stay equal to those in terrain-detail.ts, or the viewer floats or sinks.

import {
  DETAIL_GAIN, DETAIL_LIMIT, DETAIL_OCTAVES, DETAIL_PLAIN_M, DETAIL_SHARE, DETAIL_WARP, DUNE_FIRST, DUNE_HEIGHT_M, DUNE_LAST,
  PLANET_RADIUS_M, RIVER_PIECES, SMOOTH_FROM, VALLEY_DEPTH, VALLEY_LIMIT, VALLEY_SLOPE, VALLEY_WIDTHS, detailFrequency,
} from '../terrain-detail';

const float = (x: number): string => (Number.isInteger(x) ? x.toFixed(1) : String(x));

/**
 * Positions are kept relative to the point under the viewer. A float cannot hold both the planet
 * and a pebble, so everything that depends on that point alone is worked out on the CPU.
 */
export const terrainGlsl = /* glsl */ `
uniform sampler2D uHeightMap;
uniform sampler2D uLand;         // ruggedness, smoothness and dunes of each cell
uniform sampler2D uWater;        // river flow, its direction, and lake depth
uniform int uSeed;
uniform vec3 uNadir;             // the point under the viewer, on the unit sphere
uniform ivec2 uNadirCell;        // and its place on the grid, as a cell and a fraction
uniform vec2 uNadirPart;
uniform ivec3 uOctaveCell[${DETAIL_OCTAVES}]; // and in the noise of each octave
uniform vec3 uOctavePart[${DETAIL_OCTAVES}];

const float PI = 3.141592653589793;
const float PLANET_RADIUS_M = ${float(PLANET_RADIUS_M)};

const int DETAIL_OCTAVES = ${DETAIL_OCTAVES};

struct Terrain {
  float height;  // m; below zero is sea
  vec3 slope;    // uphill, metres per metre
  float river;   // share of this place under a river
  float lake;    // depth of the lake here (m), or 0
  float mottle;  // uneven ground cover: equally strong at every size, so there is some at any distance
  ivec2 cell;    // where the map was read
  vec2 part;
};

// Twin.
vec3 cornerSlope(ivec3 c, int octave) {
  uint h = uint(c.x) * 0x8da6b343u ^ uint(c.y) * 0xd8163841u ^ uint(c.z) * 0xcb1ab31fu ^ uint(octave + 1) * 0x9e3779b9u;
  h = (h ^ (h >> 15)) * 0x2c1b3c6du;
  h = (h ^ (h >> 12)) * 0x297a2d39u;
  h ^= h >> 15;
  return vec3(uvec3(h, h >> 10, h >> 20) & 1023u) / 511.5 - 1.0;
}

// Twin. Value in x, slope in yzw.
vec4 slopeNoise(ivec3 cell, vec3 f, int octave) {
  vec3 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0), du = 30.0 * f * f * (f * (f - 2.0) + 1.0);
  vec4 sum = vec4(0.0);
  for (int corner = 0; corner < 8; corner++) {
    ivec3 at = ivec3(corner & 1, (corner >> 1) & 1, corner >> 2);
    vec3 a = vec3(at), g = cornerSlope(cell + at, octave);
    float rise = dot(g, f - a);
    vec3 w = mix(1.0 - u, u, a), dw = mix(-du, du, a);
    sum += vec4(w.x * w.y * w.z * rise,
                w.x * w.y * w.z * g + rise * vec3(dw.x * w.y * w.z, w.x * dw.y * w.z, w.x * w.y * dw.z));
  }
  return sum;
}

vec4 octaveAt(int i, vec3 offset) {
  vec3 q = uOctavePart[i] + offset * (${float(detailFrequency(0))} * exp2(float(i)));
  vec3 cell = floor(q);
  return slopeNoise(uOctaveCell[i] + ivec3(cell), q - cell, i + DETAIL_OCTAVES * uSeed);
}

/** Share of an octave to draw: none of what is finer than the mesh or the pixels can show. */
float octaveShare(int i, float finest) {
  return smoothstep(1.5, 4.0, 1.0 / (${float(detailFrequency(0))} * exp2(float(i)) * finest));
}

// Twin.
ivec2 wrapped(ivec2 cell, int size) {
  if (cell.y < 0) cell = ivec2(cell.x + size / 2, -1 - cell.y);
  if (cell.y >= size) cell = ivec2(cell.x + size / 2, 2 * size - 1 - cell.y);
  cell.x = ((cell.x % size) + size) % size;
  return cell;
}

float heightAt(ivec2 cell, int size) { return texelFetch(uHeightMap, wrapped(cell, size), 0).r; }

// Twin. Ruggedness, smoothness and dunes, blended between cells.
vec3 landAt(vec2 st, ivec2 origin, int size) {
  if (textureSize(uLand, 0).x != size) return vec3(1.0, 0.0, 0.0);
  ivec2 cell = origin + ivec2(floor(st));
  vec2 f = fract(st);
  vec3 south = mix(texelFetch(uLand, wrapped(cell, size), 0).rgb, texelFetch(uLand, wrapped(cell + ivec2(1, 0), size), 0).rgb, f.x);
  vec3 north = mix(texelFetch(uLand, wrapped(cell + ivec2(0, 1), size), 0).rgb, texelFetch(uLand, wrapped(cell + ivec2(1, 1), size), 0).rgb, f.x);
  return mix(south, north, f.y) * vec3(255.0 / 128.0, 1.0, 1.0);
}

// ── Rivers and lakes ──

struct Stream { float flow; ivec2 next; };

// Twin.
ivec2 riverStep(int direction) {
  return direction > 8 ? ivec2(0) : ivec2(direction % 3 - 1, 1 - direction / 3);
}

Stream streamAt(ivec2 cell, int size) {
  if (cell.y < 0 || cell.y >= size) return Stream(0.0, ivec2(0));
  cell.x = ((cell.x % size) + size) % size;
  ivec2 water = ivec2(texelFetch(uWater, cell, 0).rg * 255.0 + 0.5);
  return Stream(float(water.x), riverStep(water.y));
}

/** Whether a river or its valley is large enough to show; most of the work is for those that are. */
bool shows(float flow, float relief, float finestM, float pixelM) {
  if (flow < 0.5) return false;
  float width = 15.0 * pow(10.0, flow / 80.0);
  return width > 0.04 * pixelM || ${float(VALLEY_WIDTHS)} * width + ${float(VALLEY_SLOPE)} * relief > finestM;
}

// Twin.
float crossing(float from, float to) { return min(from, 0.5 * (from + to)); }

/** Way from a line to a point, and in z how far along the line the nearest place lies. Twin. */
vec3 fromLine(vec2 p, vec2 a, vec2 b) {
  vec2 along = b - a;
  float part = clamp(dot(p - a, along) / max(dot(along, along), 1e-12), 0.0, 1.0);
  return vec3(p - a - part * along, part);
}

// Twin. uphill is the slope eastward and northward.
void cutValley(inout Terrain t, inout vec2 uphill, float land, float relief, float finestM, float pixelM, float flow, float level, vec2 way, float strength) {
  float width = 15.0 * pow(10.0, flow / 80.0), far = length(way);
  float inner = 0.6 * width, outer = ${float(VALLEY_WIDTHS)} * width + ${float(VALLEY_SLOPE)} * relief;
  float x = clamp((far - inner) / (outer - inner), 0.0, 1.0);
  float seen = strength * smoothstep(1.0, 3.0, outer / finestM);
  float share = (1.0 - x * x * (3.0 - 2.0 * x)) * seen;
  float drop = clamp(level - ${float(VALLEY_DEPTH)} * relief, land - ${float(VALLEY_LIMIT)} * relief, land) - t.height;
  uphill = (1.0 - share) * uphill - drop * seen * 6.0 * x * (1.0 - x) / (outer - inner) * way / max(far, 1e-3);
  t.height += share * drop;
  float shown = max(width, pixelM);
  t.river = max(t.river, (1.0 - smoothstep(0.35, 0.65, far / shown)) * min(1.0, width / shown) * strength);
}

/**
 * Cut the valleys of the rivers in this cell into the ground, and level its lakes. Within a cell, rivers run from
 * the edges where others enter, past the centre, to the edge where the water leaves. Twin.
 */
void addWater(inout Terrain t, inout vec2 uphill, float land, float relief, float cosLat, float finestM, float pixelM, int size) {
  t.river = t.lake = 0.0;
  if (land <= 0.0 || textureSize(uWater, 0).x != size) return; // at sea there are none
  if (pixelM == 0.0 && finestM > 8000.0) return; // mesh points too far apart for any valley
  vec2 metres = vec2(2.0 * max(cosLat, 0.02), 1.0) * PI * PLANET_RADIUS_M / float(size);
  vec2 centre = floor(t.part + 0.5), p = (t.part - centre) * metres;
  ivec2 cell = t.cell + ivec2(centre);
  Stream here = streamAt(cell, size);
  vec2 end = 0.5 * vec2(here.next) * metres;
  float level0 = heightAt(cell, size), mouth = crossing(level0, heightAt(cell + here.next, size));
  for (int k = 0; k < 9; k++) {
    ivec2 from = ivec2(k % 3 - 1, k / 3 - 1);
    Stream there = here; // k = 4 is the spring in this cell
    if (k != 4) {
      there = streamAt(cell + from, size);
      if (there.next != -from) continue;
    }
    if (!shows(max(there.flow, here.flow * step(0.5, there.flow)), relief, finestM, pixelM)) continue;
    vec2 a = 0.5 * vec2(from) * metres, before = a, way = vec2(1e9);
    float spring = k == 4 ? level0 : crossing(heightAt(cell + from, size), level0), along = 0.0;
    for (int n = 1; n <= ${RIVER_PIECES}; n++) {
      float s = float(n) / ${float(RIVER_PIECES)};
      vec2 point = (1.0 - s) * (1.0 - s) * a + s * s * end; // a curve that bends at the centre
      vec3 line = fromLine(p, before, point);
      if (dot(line.xy, line.xy) < dot(way, way)) { way = line.xy; along = (float(n - 1) + line.z) / ${float(RIVER_PIECES)}; }
      before = point;
    }
    float level = (1.0 - along) * (1.0 - along) * spring + 2.0 * along * (1.0 - along) * min(level0, spring) + along * along * mouth;
    float strength = (k == 4 ? smoothstep(0.0, 0.8, along) : 1.0) * (here.flow < 0.5 ? 1.0 - smoothstep(0.0, 0.8, along) : 1.0);
    cutValley(t, uphill, land, relief, finestM, pixelM, there.flow + along * max(here.flow - there.flow, 0.0), level, way, strength);
  }
  // Rivers that slip past a corner of this cell, between two of its neighbours.
  for (int k = 0; k < 4; k++) {
    ivec2 corner = ivec2(k & 1, k >> 1) * 2 - 1;
    Stream a = streamAt(cell + ivec2(corner.x, 0), size), b = streamAt(cell + ivec2(0, corner.y), size);
    bool down = a.next == ivec2(-corner.x, corner.y), up = b.next == ivec2(corner.x, -corner.y);
    if (!down && !up) continue;
    float flow = down ? a.flow : b.flow;
    if (!shows(flow, relief, finestM, pixelM)) continue;
    float top = heightAt(cell + ivec2(corner.x, 0), size), side = heightAt(cell + ivec2(0, corner.y), size);
    vec2 way = fromLine(p, vec2(float(corner.x) * metres.x, 0.0), vec2(0.0, float(corner.y) * metres.y)).xy;
    cutValley(t, uphill, land, relief, finestM, pixelM, flow, down ? crossing(top, side) : crossing(side, top), way, 1.0);
  }

  // A lake is level, and covers the part of its cells that is nearer to it than to dry land.
  float share = 0.0, level = 0.0, deep = 0.0;
  for (int k = 0; k < 4; k++) {
    ivec2 at = ivec2(k & 1, k >> 1), c = wrapped(t.cell + at, size);
    float depth = floor(texelFetch(uWater, c, 0).b * 255.0 + 0.5);
    if (depth == 0.0) continue;
    vec2 near = mix(1.0 - t.part, t.part, vec2(at));
    float weight = near.x * near.y;
    share += weight;
    level += weight * (texelFetch(uHeightMap, c, 0).r + depth);
    deep += weight * depth;
  }
  if (share <= 0.0) return;
  float flat_ = smoothstep(0.35, 0.5, share);
  t.height = mix(t.height, level / share, flat_);
  uphill *= 1.0 - flat_;
  if (share >= 0.5) t.lake = deep;
}

// Twin, as are the two below.
vec4 cubicWeights(float f) {
  float f2 = f * f, f3 = f2 * f;
  return vec4(-0.5 * f + f2 - 0.5 * f3, 1.0 - 2.5 * f2 + 1.5 * f3,
              0.5 * f + 2.0 * f2 - 1.5 * f3, -0.5 * f2 + 0.5 * f3);
}

vec4 cubicSlopes(float f) {
  float f2 = f * f;
  return vec4(-0.5 + 2.0 * f - 1.5 * f2, -5.0 * f + 4.5 * f2,
              0.5 + 4.0 * f - 4.5 * f2, -f + 1.5 * f2);
}

/** Terrain at uNadir + offset, leaving out detail smaller than \`finest\` (globe radii). Rivers are at least a pixel wide. */
Terrain terrainAt(vec3 offset, float finest, float pixel) {
  vec3 p = uNadir + offset;
  int size = textureSize(uHeightMap, 0).x;
  float cosLat = max(length(p.xz), 1e-4), nadirCos = length(uNadir.xz);
  // Longitude and latitude from the point under the viewer, without losing small differences.
  float lon = atan(uNadir.x * offset.z - uNadir.z * offset.x, nadirCos * nadirCos + dot(uNadir.xz, offset.xz));
  float cosChange = -offset.y * (2.0 * uNadir.y + offset.y) / (cosLat + nadirCos);
  float lat = atan(offset.y * nadirCos - uNadir.y * cosChange, cosLat * nadirCos + p.y * uNadir.y);
  vec2 st = uNadirPart + vec2(lon / (2.0 * PI), lat / PI) * float(size);
  vec3 character = landAt(st, uNadirCell, size); // ruggedness, smoothness, dunes

  float detail = 0.0, mottle = 0.0, gain = 1.0, sand = 0.0;
  vec3 detailSlope = vec3(0.0), sandSlope = vec3(0.0), shift = vec3(0.0);
  for (int i = 0; i < ${DETAIL_OCTAVES}; i++) {
    float share = octaveShare(i, finest);
    if (share <= 0.0) break;
    float k = ${float(detailFrequency(0))} * exp2(float(i));
    vec4 n = octaveAt(i, offset) * share;
    float height = gain * mix(1.0, exp2(-float(max(i - ${SMOOTH_FROM}, 0))), character.y);
    detail += height * n.x;
    mottle += n.x;
    detailSlope += height * k * n.yzw;
    if (i >= ${DUNE_FIRST} && i <= ${DUNE_LAST}) {
      float dune = exp2(float(${DUNE_FIRST} - i));
      sand += dune * (0.4 * share - 2.0 * abs(n.x));
      sandSlope -= dune * 2.0 * sign(n.x) * k * n.yzw;
    }
    shift += ${float(DETAIL_WARP)} / k * cross(p, n.yzw);
    gain *= ${float(DETAIL_GAIN)};
  }

  // The wider detail bends coasts and rivers.
  st += vec2((p.x * shift.z - p.z * shift.x) / (cosLat * cosLat) / (2.0 * PI), shift.y / cosLat / PI) * float(size);

  Terrain t;
  vec2 whole = floor(st);
  t.cell = uNadirCell + ivec2(whole);
  t.part = st - whole;
  vec4 wx = cubicWeights(t.part.x), wy = cubicWeights(t.part.y);
  vec4 dx = cubicSlopes(t.part.x), dy = cubicSlopes(t.part.y);
  vec3 land = vec3(0.0); // height, and its change per cell eastward and northward
  for (int j = 0; j < 4; j++) {
    vec4 row;
    for (int i = 0; i < 4; i++) row[i] = heightAt(t.cell + ivec2(i - 1, j - 1), size);
    float value = dot(row, wx);
    land += vec3(value * wy[j], dot(row, dx) * wy[j], value * dy[j]);
  }

  // Cells narrow towards the poles; the floor stops noise there from turning into spikes.
  vec2 fall = vec2(land.y / (2.0 * max(cosLat, 0.15)), land.z);
  float room = ${float(DETAIL_LIMIT)} * max(land.x, 0.0);
  float wanted = ${float(DETAIL_SHARE)} * character.x * length(fall) + ${float(DETAIL_PLAIN_M)};
  float size0 = wanted * room / (wanted + room + 1e-6);
  float dunes = ${float(DUNE_HEIGHT_M)} * character.z * room / (room + ${float(DUNE_HEIGHT_M)});

  vec3 east = vec3(-p.z, 0.0, p.x) / cosLat, north = cross(east, p);
  t.mottle = mottle;
  t.height = land.x + size0 * detail + dunes * sand;
  vec3 rough = (size0 * detailSlope + dunes * sandSlope) / PLANET_RADIUS_M;
  vec2 uphill = fall * float(size) / (PI * PLANET_RADIUS_M) + vec2(dot(rough, east), dot(rough, north));
  addWater(t, uphill, land.x, size0, cosLat, max(finest, 1e-9) * PLANET_RADIUS_M, pixel * PLANET_RADIUS_M, size);
  t.slope = uphill.x * east + uphill.y * north;
  return t;
}
`;

/**
 * Places the vertices. The mesh is a set of rings round the point under the viewer, close together
 * there and wider apart with distance, so triangles look about equally large everywhere. Terrain and
 * overlays all use this, which keeps overlays exactly on the surface.
 */
export const displacementGlsl = /* glsl */ `
${terrainGlsl}
uniform float uDisplacementScale;
uniform vec3 uEast;       // at the point under the viewer
uniform vec3 uNorth;
uniform float uEyeRadius; // of the viewer's position, above 1
uniform vec3 uRings;      // size of the innermost ring, growth, and growth from ring to ring

varying vec3 vOffset;     // from the point under the viewer, on the unit sphere
varying vec3 vAway;       // from the viewer to the drawn surface
varying vec3 vSurface;

/** Clip position of this vertex, raised by \`lift\` globe radii. The sea is drawn at sea level. */
vec4 placed(float lift) {
  float reach = uRings.x * exp(position.x * uRings.y);
  float angle = reach - uRings.x;
  float s = sin(angle), half_ = sin(0.5 * angle);
  vOffset = s * (position.y * uEast + position.z * uNorth) - 2.0 * half_ * half_ * uNadir;
  vec3 p = uNadir + vOffset;
  float above = max(terrainAt(vOffset, reach * uRings.z, 0.0).height, 0.0) * uDisplacementScale + lift;
  vSurface = p * (1.0 + above);
  vAway = vOffset + p * above - uNadir * uEyeRadius;
  return projectionMatrix * vec4(mat3(viewMatrix) * vAway, 1.0);
}
`;

/** Place of a direction on the grid textures. */
export const gridUvGlsl = /* glsl */ `
vec2 gridUv(vec3 p) {
  p = normalize(p);
  return vec2(atan(p.z, p.x) / 6.283185307179586 + 0.5, asin(clamp(p.y, -1.0, 1.0)) / 3.141592653589793 + 0.5);
}
`;
