// Shaders for the planet's surface, and the displacement every overlay shares with it.

import { atmosphereGlsl, CLOUD_RADIUS } from './atmosphere';
import { cloudLookupGlsl } from './clouds';

/**
 * Vertex displacement. The sea is drawn at sea level, so depths do not displace. Terrain and
 * overlays all use this, which keeps overlays exactly on the surface.
 */
export const displacementGlsl = /* glsl */ `
uniform sampler2D uHeightMap;
uniform float uDisplacementScale;

float heightTexel(ivec2 cell, int size) {
  return texelFetch(uHeightMap, ivec2((cell.x % size + size) % size, clamp(cell.y, 0, size - 1)), 0).r;
}

/**
 * Height between cell centres. Texture units blend in steps of 1/256 cell, which on a steep slope
 * is higher than the eyes of someone standing there, so blend at full precision instead.
 */
float heightBetweenCells() {
  int size = textureSize(uHeightMap, 0).x;
  vec2 st = uv * float(size) - 0.5;
  ivec2 cell = ivec2(floor(st));
  vec2 f = st - vec2(cell);
  return mix(
    mix(heightTexel(cell, size), heightTexel(cell + ivec2(1, 0), size), f.x),
    mix(heightTexel(cell + ivec2(0, 1), size), heightTexel(cell + ivec2(1, 1), size), f.x), f.y);
}

/** Point above \`position\` at the terrain surface, raised by \`lift\` globe radii. */
vec3 displaced(float lift) {
  float height = max(heightBetweenCells(), 0.0);
  return position + normal * (height * uDisplacementScale + lift);
}
`;

export const globeVertexShader = /* glsl */ `
${displacementGlsl}
varying vec3 vDirection;
varying vec3 vSurface;

void main() {
  vDirection = position; // the globe is never rotated, so this is also world space
  vSurface = displaced(0.0);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(vSurface, 1.0);
}
`;

export const globeFragmentShader = /* glsl */ `
uniform sampler2D uHeightMap;
uniform sampler2D uGround; // colour, with the share of snow or ice in alpha
uniform float uReliefStrength;
${atmosphereGlsl}
${cloudLookupGlsl}

varying vec3 vDirection;
varying vec3 vSurface;

const float PI = 3.141592653589793;
const float PLANET_RADIUS_M = 6371000.0;
const float CLOUD_HEIGHT = ${(CLOUD_RADIUS - 1).toFixed(4)};

float heightAt(ivec2 cell, int size) {
  // Rows beyond a pole continue on the opposite meridian; columns wrap.
  if (cell.y < 0) cell = ivec2(cell.x + size / 2, -1 - cell.y);
  if (cell.y >= size) cell = ivec2(cell.x + size / 2, 2 * size - 1 - cell.y);
  cell.x = ((cell.x % size) + size) % size;
  return texelFetch(uHeightMap, cell, 0).r;
}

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

/**
 * Smooth (Catmull-Rom) height in x, and its change per cell eastward and northward in yz. Passes
 * through every simulated height, so single-cell islands survive.
 */
vec3 terrain(vec2 uv) {
  int size = textureSize(uHeightMap, 0).x;
  vec2 st = uv * float(size) - 0.5;
  ivec2 base = ivec2(floor(st));
  vec2 f = st - vec2(base);
  vec4 wx = cubicWeights(f.x), wy = cubicWeights(f.y);
  vec4 dx = cubicSlopes(f.x), dy = cubicSlopes(f.y);
  vec3 sum = vec3(0.0);
  for (int j = 0; j < 4; j++) {
    vec4 row;
    for (int i = 0; i < 4; i++) row[i] = heightAt(base + ivec2(i - 1, j - 1), size);
    float value = dot(row, wx);
    sum += vec3(value * wy[j], dot(row, dx) * wy[j], value * dy[j]);
  }
  return sum;
}

/** Surface normal from true slopes, steepened by uReliefStrength so relief shows from orbit. */
vec3 reliefNormal(vec3 p, vec2 slopePerCell) {
  float size = float(textureSize(uHeightMap, 0).x);
  float cosLat = length(p.xz);
  vec3 east = vec3(-p.z, 0.0, p.x) / max(cosLat, 1e-4);
  vec3 north = cross(east, p);
  float cellNorthM = PI * PLANET_RADIUS_M / size;
  // Cells narrow towards the poles; the floor stops noise there from turning into spikes.
  float cellEastM = 2.0 * cellNorthM * max(cosLat, 0.15);
  vec2 slope = slopePerCell / vec2(cellEastM, cellNorthM);
  return normalize(p - uReliefStrength * (slope.x * east + slope.y * north));
}

/**
 * Light that comes back out of the sea. Water swallows red within metres and blue only after a
 * hundred, so shallow banks shine turquoise and the open ocean is dark blue.
 */
vec3 seaColor(float h) {
  const vec3 OPEN_SEA = vec3(0.008, 0.028, 0.075), COASTAL = vec3(0.016, 0.058, 0.085), SAND = vec3(0.34, 0.33, 0.27);
  float depth = max(-h, 0.0);
  vec3 water = mix(COASTAL, OPEN_SEA, smoothstep(50.0, 2500.0, depth)); // rivers feed plankton near land
  vec3 clarity = exp(-2.0 * vec3(0.35, 0.055, 0.035) * (depth + 4.0)); // down to the bottom and back
  return mix(water, SAND, clarity);
}

float ripple(vec3 p) {
  vec3 i = floor(p), f = fract(p);
  f = f * f * (3.0 - 2.0 * f);
  vec4 a = vec4(0.0, 57.0, 113.0, 170.0) + dot(i, vec3(1.0, 57.0, 113.0));
  vec4 low = fract(sin(a) * 43758.5453), high = fract(sin(a + 1.0) * 43758.5453);
  vec4 x = mix(low, high, f.x);
  return mix(mix(x.x, x.y, f.y), mix(x.z, x.w, f.y), f.z);
}

/** Level water with waves, as far as they are big enough to see. */
vec3 seaNormal(vec3 p, float distanceAway) {
  vec3 tilt = vec3(0.0);
  float size = 6e-7; // globe radii; about 4 m, and every further set is a few times longer
  for (int i = 0; i < 3; i++) {
    float visible = 1.0 - smoothstep(150.0, 600.0, distanceAway / size);
    if (visible > 0.0) {
      vec3 q = mod(p / size, 512.0);
      float here = ripple(q);
      tilt += visible * 0.10 * vec3(ripple(q + vec3(0.4, 0, 0)) - here, ripple(q + vec3(0, 0.4, 0)) - here, ripple(q + vec3(0, 0, 0.4)) - here);
    }
    size *= 7.0;
  }
  return normalize(p + tilt);
}

/** Sea under sun and sky: what comes out of the water, and what its rough surface mirrors. */
vec3 litSea(float h, vec3 p, vec3 toCamera, float distanceAway, vec3 sun, vec3 sky) {
  vec3 n = seaNormal(p, distanceAway);
  float cosView = max(dot(n, toCamera), 0.02), cosSun = max(dot(n, uSunDirection), 0.0);
  float mirrored = 0.02 + 0.98 * pow(1.0 - cosView, 5.0) * 0.6; // waves hide part of the grazing view
  // Sun glitter from waves raised by a 7 m/s wind (Cox and Munk, 1954).
  const float ROUGH = 0.039;
  vec3 halfway = normalize(toCamera + uSunDirection);
  float cosHalf = max(dot(n, halfway), 1e-3), cos2 = cosHalf * cosHalf;
  float facets = exp(-(1.0 - cos2) / (cos2 * ROUGH)) / ROUGH;
  float bounce = 0.02 + 0.98 * pow(1.0 - max(dot(toCamera, halfway), 0.0), 5.0);
  float glitter = bounce * facets / (4.0 * max(cosView, 0.15) * cos2 * cos2);
  return seaColor(h) * (sun * cosSun + sky) * (1.0 - mirrored) + sky * 2.2 * mirrored
       + sun * min(glitter, 1.5) * smoothstep(0.0, 0.1, cosSun);
}

vec3 toLinear(vec3 srgb) { return pow(srgb, vec3(2.2)); }

/** Ground colour blended smoothly (cubic B-spline), so no cell borders show up close. */
vec4 groundAt(vec2 uv) {
  float size = float(textureSize(uGround, 0).x);
  vec2 st = uv * size - 0.5;
  vec2 cell = floor(st), f = st - cell, f2 = f * f, f3 = f2 * f;
  vec2 w0 = (1.0 - 3.0 * f + 3.0 * f2 - f3) / 6.0, w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0;
  vec2 w3 = f3 / 6.0, near = w0 + w1, far = 1.0 - near;
  // Two linear taps per axis do the work of four.
  vec2 a = (cell - 0.5 + w1 / near) / size, b = (cell + 1.5 + w3 / far) / size;
  return near.y * (near.x * texture2D(uGround, vec2(a.x, a.y)) + far.x * texture2D(uGround, vec2(b.x, a.y)))
       + far.y * (near.x * texture2D(uGround, vec2(a.x, b.y)) + far.x * texture2D(uGround, vec2(b.x, b.y)));
}

void main() {
  vec3 p = normalize(vDirection);
  vec2 uv = vec2(atan(p.z, p.x) / (2.0 * PI) + 0.5, asin(clamp(p.y, -1.0, 1.0)) / PI + 0.5);
  vec3 relief = terrain(uv);
  float h = relief.x;

  // Anti-aliased coastline.
  float edge = max(fwidth(h) * 0.7, 1e-3);
  float land = smoothstep(-edge, edge, h);

  // The smooth sphere decides where night falls; relief only shades the lit side.
  float sunHeight = dot(p, uSunDirection);
  float daylight = smoothstep(-0.02, 0.06, sunHeight);
  // The shadow of a cloud falls where the line to the sun meets the cloud deck.
  float cloud = cloudAt(normalize(p + uSunDirection * CLOUD_HEIGHT / max(sunHeight, 0.15)));
  vec3 sun = sunlightAt(vSurface) * daylight * (1.0 - 0.65 * cloud);
  vec3 sky = skylight(sunHeight) * (1.0 + 0.5 * cloud);

  vec3 away = vSurface - cameraPosition;
  float distanceAway = length(away);
  vec3 toCamera = -away / distanceAway;

  vec4 ground = groundAt(uv);
  const vec3 SNOW = vec3(0.80, 0.84, 0.88), SEA_ICE = vec3(0.64, 0.71, 0.78);
  vec3 landAlbedo = mix(toLinear(ground.rgb), SNOW, ground.a);
  vec3 landLit = landAlbedo * (sun * max(dot(reliefNormal(p, relief.yz), uSunDirection), 0.0) + sky);
  vec3 iceLit = SEA_ICE * (sun * max(sunHeight, 0.0) + sky);
  vec3 seaLit = mix(litSea(h, p, toCamera, distanceAway, sun, sky), iceLit, ground.a);

  vec3 seen;
  vec3 air = scatter(cameraPosition, -toCamera, distanceAway, seen);
  gl_FragColor = vec4(mix(seaLit, landLit, land) * seen + air, 1.0);
  #include <tonemapping_fragment>
  #include <colorspace_fragment>
}
`;
