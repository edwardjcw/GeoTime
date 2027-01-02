// The drawn surface: the simulated height map with finer terrain added between its cells. The
// functions marked "twin" must stay equal to those in terrain-detail.ts, or the viewer floats or sinks.

import {
  DETAIL_GAIN, DETAIL_LIMIT, DETAIL_OCTAVES, DETAIL_PLAIN_M, DETAIL_SHARE, DETAIL_WARP, PLANET_RADIUS_M,
  detailFrequency,
} from '../terrain-detail';

const float = (x: number): string => (Number.isInteger(x) ? x.toFixed(1) : String(x));

/**
 * Positions are kept relative to the point under the viewer. A float cannot hold both the planet
 * and a pebble, so everything that depends on that point alone is worked out on the CPU.
 */
export const terrainGlsl = /* glsl */ `
uniform sampler2D uHeightMap;
uniform vec3 uNadir;             // the point under the viewer, on the unit sphere
uniform ivec2 uNadirCell;        // and its place on the grid, as a cell and a fraction
uniform vec2 uNadirPart;
uniform ivec3 uOctaveCell[${DETAIL_OCTAVES}]; // and in the noise of each octave
uniform vec3 uOctavePart[${DETAIL_OCTAVES}];

const float PI = 3.141592653589793;
const float PLANET_RADIUS_M = ${float(PLANET_RADIUS_M)};

struct Terrain {
  float height;  // m; below zero is sea
  vec3 slope;    // uphill, metres per metre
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
  return slopeNoise(uOctaveCell[i] + ivec3(cell), q - cell, i);
}

/** Share of an octave to draw: none of what is finer than the mesh or the pixels can show. */
float octaveShare(int i, float finest) {
  return smoothstep(1.5, 4.0, 1.0 / (${float(detailFrequency(0))} * exp2(float(i)) * finest));
}

// Twin.
float heightAt(ivec2 cell, int size) {
  if (cell.y < 0) cell = ivec2(cell.x + size / 2, -1 - cell.y);
  if (cell.y >= size) cell = ivec2(cell.x + size / 2, 2 * size - 1 - cell.y);
  cell.x = ((cell.x % size) + size) % size;
  return texelFetch(uHeightMap, cell, 0).r;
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

/** Terrain at uNadir + offset, leaving out detail smaller than \`finest\` (globe radii). */
Terrain terrainAt(vec3 offset, float finest) {
  vec3 p = uNadir + offset;
  float detail = 0.0, mottle = 0.0, gain = 1.0;
  vec3 detailSlope = vec3(0.0), shift = vec3(0.0);
  for (int i = 0; i < ${DETAIL_OCTAVES}; i++) {
    float share = octaveShare(i, finest);
    if (share <= 0.0) break;
    float k = ${float(detailFrequency(0))} * exp2(float(i));
    vec4 n = octaveAt(i, offset) * share;
    detail += gain * n.x;
    mottle += n.x;
    detailSlope += gain * k * n.yzw;
    shift += ${float(DETAIL_WARP)} / k * cross(p, n.yzw);
    gain *= ${float(DETAIL_GAIN)};
  }

  int size = textureSize(uHeightMap, 0).x;
  float cosLat = max(length(p.xz), 1e-4), nadirCos = length(uNadir.xz);
  // Longitude and latitude from the point under the viewer, without losing small differences.
  float lon = atan(uNadir.x * offset.z - uNadir.z * offset.x, nadirCos * nadirCos + dot(uNadir.xz, offset.xz));
  float cosChange = -offset.y * (2.0 * uNadir.y + offset.y) / (cosLat + nadirCos);
  float lat = atan(offset.y * nadirCos - uNadir.y * cosChange, cosLat * nadirCos + p.y * uNadir.y);
  lon += (p.x * shift.z - p.z * shift.x) / (cosLat * cosLat);
  lat += shift.y / cosLat;
  vec2 st = uNadirPart + vec2(lon / (2.0 * PI), lat / PI) * float(size);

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
  float wanted = ${float(DETAIL_SHARE)} * length(fall) + ${float(DETAIL_PLAIN_M)};
  float size0 = wanted * room / (wanted + room + 1e-6);

  vec3 east = vec3(-p.z, 0.0, p.x) / cosLat, north = cross(east, p);
  t.mottle = mottle;
  t.height = land.x + size0 * detail;
  t.slope = (fall.x * east + fall.y * north) * float(size) / (PI * PLANET_RADIUS_M)
          + size0 * (detailSlope - dot(detailSlope, p) * p) / PLANET_RADIUS_M;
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
  float above = max(terrainAt(vOffset, reach * uRings.z).height, 0.0) * uDisplacementScale + lift;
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
