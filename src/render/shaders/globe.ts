// Shaders for the planet's surface.

import { atmosphereGlsl, CLOUD_RADIUS } from './atmosphere';
import { cloudLookupGlsl } from './clouds';
import { displacementGlsl, terrainGlsl } from './terrain';
import { DETAIL_OCTAVES } from '../terrain-detail';

export const globeVertexShader = /* glsl */ `
${displacementGlsl}
void main() {
  gl_Position = placed(0.0);
}
`;

export const globeFragmentShader = /* glsl */ `
${terrainGlsl}
uniform sampler2D uWater; // river flow, its direction, and lake depth
uniform sampler2D uGround; // colour, with the share of snow or ice in alpha
uniform float uReliefStrength;
uniform float uPixelAngle; // angle between neighbouring pixels
uniform float uEyeRadius;
uniform float uFinest;
${atmosphereGlsl}
${cloudLookupGlsl}

varying vec3 vOffset;
varying vec3 vAway;
varying vec3 vSurface;

const float CLOUD_HEIGHT = ${(CLOUD_RADIUS - 1).toFixed(4)};

/**
 * Surface normal. From far away slopes are steepened, or no relief would show; on the ground they are
 * as steep as they are drawn.
 */
vec3 reliefNormal(vec3 p, vec3 slope) {
  float strength = mix(PLANET_RADIUS_M * 1e-6, uReliefStrength, smoothstep(0.02, 0.4, uEyeRadius));
  return normalize(p - strength * slope);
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

/** Level water with the waves that are big enough to see; the smallest are about 4 m long. */
vec3 seaNormal(vec3 p, float pixel) {
  vec3 tilt = vec3(0.0);
  for (int i = 10; i < ${DETAIL_OCTAVES}; i++) {
    float share = octaveShare(i, max(2.0 * pixel, uFinest));
    if (share <= 0.0) break;
    tilt += 0.045 * share * octaveAt(i, vOffset).yzw;
  }
  return normalize(p + tilt);
}

/** Sea under sun and sky: what comes out of the water, and what its rough surface mirrors. */
vec3 litSea(float h, vec3 p, vec3 toCamera, float pixel, vec3 sun, vec3 sky) {
  vec3 n = seaNormal(p, pixel);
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
vec4 groundAt(Terrain t) {
  float size = float(textureSize(uGround, 0).x);
  vec2 cell = vec2(t.cell), f = t.part, f2 = f * f, f3 = f2 * f;
  vec2 w0 = (1.0 - 3.0 * f + 3.0 * f2 - f3) / 6.0, w1 = (4.0 - 6.0 * f2 + 3.0 * f3) / 6.0;
  vec2 w3 = f3 / 6.0, near = w0 + w1, far = 1.0 - near;
  // Two linear taps per axis do the work of four.
  vec2 a = (cell - 0.5 + w1 / near) / size, b = (cell + 1.5 + w3 / far) / size;
  return near.y * (near.x * texture2D(uGround, vec2(a.x, a.y)) + far.x * texture2D(uGround, vec2(b.x, a.y)))
       + far.y * (near.x * texture2D(uGround, vec2(a.x, b.y)) + far.x * texture2D(uGround, vec2(b.x, b.y)));
}

ivec3 waterAt(ivec2 cell, int size) {
  if (cell.y < 0 || cell.y >= size) return ivec3(0, 255, 0);
  return ivec3(texelFetch(uWater, ivec2((cell.x % size + size) % size, cell.y), 0).rgb * 255.0 + 0.5);
}

/** Step to the neighbour that a river flows to, with rows counted from the south. */
ivec2 riverStep(int direction) {
  return direction > 8 ? ivec2(0) : ivec2(direction % 3 - 1, 1 - direction / 3);
}

float distanceToLine(vec2 p, vec2 a, vec2 b) {
  vec2 along = b - a;
  return length(p - a - along * clamp(dot(p - a, along) / max(dot(along, along), 1e-12), 0.0, 1.0));
}

/**
 * Share of this pixel under a river. Within a cell, rivers run from the edges where others enter,
 * past the centre, to the edge where the water leaves. They bend with the terrain's own shift.
 */
float riverShare(Terrain t, float cosLat, float pixel) {
  int size = textureSize(uWater, 0).x;
  ivec2 cell = t.cell + ivec2(floor(t.part + 0.5));
  vec2 km = vec2(2.0 * max(cosLat, 0.02), 1.0) * PI * PLANET_RADIUS_M / float(size);
  vec2 p = (t.part - floor(t.part + 0.5)) * km;
  ivec3 here = waterAt(cell, size);
  vec2 mouth = 0.5 * vec2(riverStep(here.y)) * km;
  float share = 0.0, pixelM = pixel * PLANET_RADIUS_M;
  for (int k = 0; k < 9; k++) {
    // k = 4 is the spring in this cell; it matters only where nothing else flows in.
    ivec2 from = ivec2(k % 3 - 1, k / 3 - 1);
    ivec3 there = k == 4 ? here : waterAt(cell + from, size);
    if (k != 4 && (there.y > 8 || riverStep(there.y) != -from)) continue;
    // Width from discharge (Leopold and Maddock, 1953), drawn a little wider than it is.
    float width = 15.0 * pow(10.0, float(there.x) / 80.0);
    if (width < 0.04 * pixelM) continue;
    vec2 a = 0.5 * vec2(from) * km, before = a;
    float nearest = 1e9;
    for (int i = 1; i <= 5; i++) {
      float s = float(i) / 5.0;
      vec2 point = (1.0 - s) * (1.0 - s) * a + s * s * mouth; // a curve that bends at the centre
      nearest = min(nearest, distanceToLine(p, before, point));
      before = point;
    }
    float shown = max(width, pixelM);
    share = max(share, (1.0 - smoothstep(0.35, 0.65, nearest / shown)) * min(1.0, width / shown));
  }
  return share;
}

/** Depth (m) of the lake here, or 0. */
float lakeDepth(Terrain t) {
  int size = textureSize(uWater, 0).x;
  vec4 deep = vec4(waterAt(t.cell, size).z, waterAt(t.cell + ivec2(1, 0), size).z,
                   waterAt(t.cell + ivec2(0, 1), size).z, waterAt(t.cell + ivec2(1, 1), size).z);
  vec4 near = vec4((1.0 - t.part.x) * (1.0 - t.part.y), t.part.x * (1.0 - t.part.y),
                   (1.0 - t.part.x) * t.part.y, t.part.x * t.part.y);
  return dot(vec4(greaterThan(deep, vec4(0.0))), near) < 0.5 ? 0.0 : dot(deep, near);
}

void main() {
  vec3 p = normalize(uNadir + vOffset);
  float distanceAway = length(vAway);
  vec3 toCamera = -vAway / distanceAway;
  float pixel = distanceAway * uPixelAngle / max(dot(toCamera, p), 0.25); // on the ground, globe radii
  Terrain t = terrainAt(vOffset, max(pixel, uFinest));
  float h = t.height;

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

  vec4 ground = groundAt(t);
  const vec3 SNOW = vec3(0.80, 0.84, 0.88), SEA_ICE = vec3(0.64, 0.71, 0.78);
  // Bare rock shows on steep ground, and plants and soil vary from place to place.
  const vec3 ROCK = vec3(0.17, 0.15, 0.13);
  float steep = smoothstep(0.25, 0.7, length(t.slope));
  vec3 landAlbedo = mix(toLinear(ground.rgb), ROCK, 0.7 * steep) * exp(0.22 * t.mottle);
  landAlbedo = mix(landAlbedo, SNOW, ground.a * (1.0 - 0.6 * steep));
  vec3 landLit = landAlbedo * (sun * max(dot(reliefNormal(p, t.slope), uSunDirection), 0.0) + sky);
  float lake = lakeDepth(t);
  float water = max(lake > 0.0 ? 1.0 : 0.0, riverShare(t, length(p.xz), pixel)) * (1.0 - ground.a) * (1.0 - steep);
  if (water > 0.0)
    landLit = mix(landLit, litSea(-max(lake, 15.0), p, toCamera, pixel, sun, sky), water);
  vec3 iceLit = SEA_ICE * (sun * max(sunHeight, 0.0) + sky);
  vec3 seaLit = mix(litSea(h, p, toCamera, pixel, sun, sky), iceLit, ground.a);

  vec3 seen;
  vec3 air = scatter(cameraPosition, -toCamera, distanceAway, seen);
  gl_FragColor = vec4(mix(seaLit, landLit, land) * seen + air, 1.0);
  #include <tonemapping_fragment>
  #include <colorspace_fragment>
}
`;
