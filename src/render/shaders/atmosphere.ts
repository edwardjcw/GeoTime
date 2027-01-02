// Light in the air: single scattering by gas (Rayleigh) and haze (Mie), shared by the planet's
// surface, its clouds and the sky.

/** Top of the drawn air (globe radii). Like the terrain, the air is drawn about 6 times too tall. */
export const ATMOSPHERE_TOP = 1.06;
/** Height of the cloud deck (globe radii), above the highest peaks. */
export const CLOUD_RADIUS = 1.011;

/**
 * Needs `uSunDirection`. Brightness is relative to a white surface under the noon sun.
 * `scatter` walks a ray and returns the light the air sends towards the viewer; `seen` is
 * the share of light from the far end that gets through.
 */
export const atmosphereGlsl = /* glsl */ `
uniform vec3 uSunDirection; // unit length
uniform float uAirSteps;
// Light lost on the way straight up at sea level, for red, green and blue: see airOf in weather.ts.
uniform vec3 uGasDepth;  // scattered
uniform vec3 uAbsorbed;  // swallowed by ozone and organic haze
uniform vec3 uSkylight;  // from the whole sky at noon
uniform float uSunlight; // against today's

const float AIR_TOP = ${ATMOSPHERE_TOP.toFixed(3)};
// Scale heights of gas and haze: 8.5 and 1.2 km, at the vertical scale of the terrain.
const float GAS_H = 0.0085, HAZE_H = 0.0015;
const float HAZE_DEPTH = 0.03;

/** Air along a ray to space, in vertical columns at sea level (after Schueler's Chapman fit). */
float airMass(float height, float cosZenith, float scale) {
  float x = 1.0 / scale, r = x + height / scale;
  float c = sqrt(r);
  float here = exp(-height / scale);
  if (cosZenith >= 0.0) return c / (c * cosZenith + 1.0) * here;
  float x0 = sqrt(max(1.0 - cosZenith * cosZenith, 0.0)) * r;
  return 2.0 * sqrt(x0) * exp(min(x - x0, 8.0)) - c / (1.0 - c * cosZenith) * here;
}

/** Share of sunlight that reaches a point. */
vec3 sunlightAt(vec3 p) {
  float r = length(p), mu = dot(p, uSunDirection) / r, h = max(r - 1.0, 0.0);
  return uSunlight * exp(-max((uGasDepth + uAbsorbed) * airMass(h, mu, GAS_H) + HAZE_DEPTH * airMass(h, mu, HAZE_H), 0.0));
}

/** Light from the whole sky on level ground: blue by day, fading after sunset. */
vec3 skylight(float sunHeight) {
  return uSunlight * uSkylight * smoothstep(-0.14, 0.35, sunHeight) + vec3(0.010, 0.013, 0.020);
}

/** Near and far distance at which a ray crosses a sphere about the origin; x > y when it misses. */
vec2 crossSphere(vec3 from, vec3 ray, float radius) {
  float b = dot(from, ray);
  // The nearest point is subtracted first: squares of large distances would lose the small difference.
  vec3 nearest = from - b * ray;
  float d = radius * radius - dot(nearest, nearest);
  if (d < 0.0) return vec2(1.0, -1.0);
  d = sqrt(d);
  return vec2(-b - d, -b + d);
}

vec3 scatter(vec3 from, vec3 ray, float end, out vec3 seen) {
  vec2 air = crossSphere(from, ray, AIR_TOP);
  float start = max(air.x, 0.0);
  float stop = min(air.y, end);
  seen = vec3(1.0);
  if (stop <= start) return vec3(0.0);
  float mu = dot(ray, uSunDirection);
  float gasPhase = 0.1875 * (1.0 + mu * mu);
  const float G = 0.76;
  float hazePhase = 0.25 * (1.0 - G * G) / pow(1.0 + G * G - 2.0 * G * mu, 1.5);
  vec3 light = vec3(0.0);
  float stride = (stop - start) / uAirSteps;
  for (float i = 0.0; i < uAirSteps; i++) {
    vec3 p = from + ray * (start + (i + 0.5) * stride);
    float h = max(length(p) - 1.0, 0.0);
    float thin = exp(-h / GAS_H) / GAS_H;
    vec3 gas = uGasDepth * thin;
    float haze = HAZE_DEPTH / HAZE_H * exp(-h / HAZE_H);
    vec3 all = gas + haze + uAbsorbed * thin + 1e-9;
    vec3 lost = exp(-all * stride);
    vec3 source = (gas * gasPhase + haze * hazePhase) / all * sunlightAt(p);
    // Light scattered a second time keeps twilight and the horizon from going too dark.
    source += 0.6 * gas / all * skylight(dot(p, uSunDirection) / length(p));
    light += seen * source * (1.0 - lost);
    seen *= lost;
  }
  return light;
}
`;

export const skyVertexShader = /* glsl */ `
varying vec3 vPosition;
void main() {
  vPosition = position;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}
`;

/** The air against space. Drawn on the inside of a shell, so it works from orbit and from the ground. */
export const skyFragmentShader = /* glsl */ `
${atmosphereGlsl}
varying vec3 vPosition;

void main() {
  vec3 ray = normalize(vPosition - cameraPosition);
  vec3 seen;
  vec3 light = scatter(cameraPosition, ray, 1e9, seen);
  // The sun's disc, half a degree wide with a soft rim.
  float disc = smoothstep(0.99996, 0.999985, dot(ray, uSunDirection));
  light += disc * 60.0 * seen;
  gl_FragColor = vec4(light, 1.0);
  #include <tonemapping_fragment>
  #include <colorspace_fragment>
  float bright = max(gl_FragColor.r, max(gl_FragColor.g, gl_FragColor.b));
  gl_FragColor.a = max(1.0 - dot(seen, vec3(0.333)), max(bright, smoothstep(0.02, 0.2, bright))); // day outshines stars
  gl_FragColor.rgb /= max(gl_FragColor.a, 1e-4); // blended with the stars behind
}
`;

// ── Stars ────────────────────────────────────────────────────────────────────

export const starVertexShader = /* glsl */ `
attribute float brightness;
varying float vBrightness;
void main() {
  vBrightness = brightness;
  // Infinitely far away: turning the camera moves them, travelling does not.
  gl_Position = projectionMatrix * vec4(mat3(viewMatrix) * position, 1.0);
  gl_Position.z = gl_Position.w * 0.999999;
  gl_PointSize = 1.0 + 1.5 * brightness;
}
`;

export const starFragmentShader = /* glsl */ `
varying float vBrightness;
void main() {
  gl_FragColor = vec4(vec3(0.9, 0.94, 1.0), 0.15 + 0.7 * vBrightness);
}
`;
