// Clouds: the simulated cover, broken up into cells, streaks and swirls.

import { atmosphereGlsl } from './atmosphere';
import { terrainGlsl } from './terrain';
import { STORM_COUNT, WIND_BYTE_CALM, WIND_BYTE_MS } from '../weather';

export const cloudBakeVertexShader = /* glsl */ `
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = vec4(position.xy, 0.0, 1.0);
}
`;

/**
 * Draws cloud thickness for the whole globe once per new map. The pattern is made up; how much of each
 * place it covers, whether in heaps or sheets, how dense it is and where storms stand come from the simulation.
 */
export const cloudBakeFragmentShader = /* glsl */ `
uniform sampler2D uCover; // share of sky covered, heaps, density
uniform vec4 uStorms[${STORM_COUNT}]; // direction and reach
uniform float uSeed;
varying vec2 vUv;

const float PI = 3.141592653589793;

float hash(vec3 p) {
  p = fract(p * 0.3183099 + 0.1);
  p *= 17.0;
  return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise(vec3 p) {
  vec3 i = floor(p), f = fract(p);
  f = f * f * (3.0 - 2.0 * f);
  return mix(
    mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
    mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y),
    f.z);
}

/** Cloud sizes follow a power law from cells of a few km to weather systems of thousands. */
float fbm(vec3 p) {
  float sum = 0.0, size = 0.5;
  for (int i = 0; i < 7; i++) {
    sum += size * (noise(p) - 0.5);
    p = p.yzx * 2.03 + 11.7;
    size *= 0.58;
  }
  return sum;
}

vec3 turnAbout(vec3 p, vec3 axis, float angle) {
  return p * cos(angle) + cross(axis, p) * sin(angle) + axis * dot(axis, p) * (1.0 - cos(angle));
}

/** Turns the lattice of small noise away from latitudes, where its rows would show. */
const mat3 TILT = mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6);

void main() {
  float lon = (vUv.x - 0.5) * 2.0 * PI, lat = (vUv.y - 0.5) * PI;
  vec3 p = vec3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon));

  // Lows: clouds wind in around them, left-handed in the south.
  float storms = 0.0;
  for (int i = 0; i < ${STORM_COUNT}; i++) {
    vec3 centre = uStorms[i].xyz;
    float reach = uStorms[i].w;
    if (reach == 0.0) continue;
    float side = centre.y < 0.0 ? -1.0 : 1.0;
    float d = length(p - centre) / reach;
    float pull = exp(-d * d);
    p = turnAbout(p, centre, side * 3.2 * pull * (1.0 - 0.35 * d));
    // A tight storm is a cyclone, with a clear eye.
    float tight = smoothstep(0.1, 0.07, reach);
    storms += (0.35 + 0.5 * tight) * pull * mix(1.0, smoothstep(0.08, 0.2, d), tight);
  }

  // Winds blow mostly along latitudes, so cloud is drawn out east to west.
  vec3 q = vec3(p.x, p.y * 1.9, p.z) * 2.6 + uSeed * 3.1;
  vec3 bend = vec3(fbm(q + 5.2), fbm(q + 17.3), fbm(q + 31.9));
  // Rising air makes heaps with gaps between them; gentle lifting makes sheets.
  vec3 kind = texture2D(uCover, vUv).rgb;
  float shape = fbm(q * 1.35 + 1.5 * bend) * mix(1.1, 0.75, kind.g)
              + mix(0.15, 0.3, kind.g) * fbm(TILT * q * 9.0 + 3.0 * bend) + 0.35 * kind.g * fbm(TILT * q * 31.0 + 4.0 * bend);

  // Share of the noise above a level is the simulated cover; its spread is about 0.15.
  float cover = clamp(kind.r + storms * 0.4, 0.02, 0.9);
  float level = -0.15 * 0.55 * log(cover / (1.0 - cover)); // inverse of a bell curve, nearly
  float thick = smoothstep(level - 0.04, level + mix(0.42, 0.28, kind.g), shape) * min(1.0, kind.b + storms);
  gl_FragColor = vec4(vec3(thick), 1.0);
}
`;

/** Needs uClouds (longitude wraps, so the texture repeats sideways). */
export const cloudLookupGlsl = /* glsl */ `
uniform sampler2D uClouds;
uniform float uCloudiness; // 0 when clouds are switched off

uniform sampler2D uWind;
// Clouds ride the wind for a while, fading in and out, while a second set half a cycle behind takes turns.
uniform vec3 uDrift; // how far each set has come (seconds of wind over the globe's radius), and the share of the second

vec2 cloudUv(vec3 p) {
  return vec2(atan(p.z, p.x) / 6.283185307179586 + 0.5, asin(clamp(p.y, -1.0, 1.0)) / 3.141592653589793 + 0.5);
}

/** Way (globe radii) that wind carries a cloud in one unit of uDrift. */
vec3 windAt(vec3 p) {
  vec2 wind = (textureLod(uWind, cloudUv(p), 0.0).rg - ${WIND_BYTE_CALM.toFixed(6)}) * ${WIND_BYTE_MS.toFixed(3)};
  vec3 east = vec3(-p.z, 0.0, p.x) / max(length(p.xz), 0.05);
  return wind.x * east + wind.y * cross(east, p);
}

float cloudAt(vec3 p) {
  if (uCloudiness == 0.0) return 0.0;
  if (uDrift == vec3(0.0)) return textureLod(uClouds, cloudUv(p), 0.0).r; // standing still
  vec3 wind = windAt(p);
  return mix(textureLod(uClouds, cloudUv(normalize(p - uDrift.x * wind)), 0.0).r,
             textureLod(uClouds, cloudUv(normalize(p - uDrift.y * wind)), 0.0).r, uDrift.z) * uCloudiness;
}
`;

export const cloudVertexShader = /* glsl */ `
varying vec3 vPosition;
void main() {
  vPosition = position;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}
`;

export const cloudFragmentShader = /* glsl */ `
${atmosphereGlsl}
${cloudLookupGlsl}
${terrainGlsl}
uniform float uPixelAngle;
uniform float uFinest;
varying vec3 vPosition;

void main() {
  vec3 p = normalize(vPosition);
  float thick = cloudAt(p);
  if (thick < 0.004) discard;
  vec3 wind = uDrift == vec3(0.0) ? vec3(0.0) : windAt(p);
  // Billows too small for the baked picture, strongest at the edges of clouds.
  float pixel = distance(vPosition, cameraPosition) * uPixelAngle, billow = 0.0, size = 1.0;
  for (int i = 2; i < 9; i++) {
    float share = octaveShare(i, max(pixel, uFinest));
    if (share <= 0.0) break;
    float one = uDrift.z < 1.0 ? octaveAt(i, p - uDrift.x * wind - uNadir).x : 0.0;
    float other = uDrift.z > 0.0 ? octaveAt(i, p - uDrift.y * wind - uNadir).x : 0.0;
    billow += size * share * mix(one, other, uDrift.z);
    size *= 0.65;
  }
  thick = clamp(thick + 2.4 * billow * thick * (1.0 - 0.6 * thick), 0.0, 1.0);

  float sunHeight = dot(p, uSunDirection);
  // Tops facing the sun are bright and the far sides grey: compare with the cloud a little sunward.
  vec3 sunward = normalize(uSunDirection - sunHeight * p + 1e-5);
  float shade = clamp(thick - cloudAt(normalize(p + sunward * 0.006)), -0.5, 0.5);
  vec3 sun = sunlightAt(p * 1.011) * smoothstep(-0.10, 0.25, sunHeight) * (0.25 + 0.75 * max(sunHeight, 0.0));
  float lit = 0.80 * (1.0 + 0.55 * shade);
  // Seen from below, thick cloud is grey.
  bool below = dot(cameraPosition, cameraPosition) < dot(vPosition, vPosition);
  if (below) lit *= mix(0.9, 0.35, thick);
  vec3 color = lit * sun + 0.8 * skylight(sunHeight);

  vec3 away = vPosition - cameraPosition;
  float far = length(away);
  vec3 seen;
  vec3 air = scatter(cameraPosition, away / far, far, seen);
  gl_FragColor = vec4(color * seen + air, 1.0);
  #include <tonemapping_fragment>
  #include <colorspace_fragment>
  gl_FragColor.a = 1.0 - exp(-3.5 * thick);
}
`;
