import { Color, Matrix4, NearestFilter, NoBlending, ShaderMaterial, SRGBColorSpace, TextureLoader, Vector3, Vector4 } from "three";
import materialSource from "./assets/reference/Unity_Hand_Medium.mat";
import fingerMaskSource from "./assets/reference/CombinedFingerIndexHighlight.png";

function property(name) {
  const value = materialSource.match(new RegExp(`^\\s*- ${name}: (.+)$`, "m"))?.[1];
  if (!value) throw new Error(`Missing ${name} in Unity_Hand_Medium.mat`);
  return value;
}

function channels(name) {
  return Array.from(property(name).matchAll(/[rgba]:\s*([-\d.e+]+)/gi), ([, value]) => Number(value));
}

function color(name) {
  const [r, g, b, a] = channels(name);
  const linear = new Color().setRGB(r, g, b, SRGBColorSpace);
  return new Vector4(linear.r, linear.g, linear.b, a);
}

export function loadFingerMask(onLoad) {
  const texture = new TextureLoader().load(fingerMaskSource, onLoad);
  // Red is a bit mask. Point sampling and no color conversion preserve its bits.
  texture.magFilter = texture.minFilter = NearestFilter;
  texture.generateMipmaps = false;
  return texture;
}

const vertexShader = /* glsl */ `
  #include <common>
  #include <skinning_pars_vertex>

  varying vec2 surfaceUv;
  varying vec3 surfaceViewNormal;
  varying vec3 surfaceViewPosition;
  #ifdef HAND_SURFACE
    uniform mat4 worldToWrist;
    varying vec3 wristPositionMeters;
  #endif

  void main() {
    #include <beginnormal_vertex>
    #include <skinbase_vertex>
    #include <skinnormal_vertex>
    #include <defaultnormal_vertex>
    #include <begin_vertex>
    #include <skinning_vertex>
    #include <project_vertex>

    surfaceUv = uv;
    surfaceViewNormal = transformedNormal;
    surfaceViewPosition = mvPosition.xyz;
    #ifdef HAND_SURFACE
      // Hand FBX bone space is in centimeters.
      wristPositionMeters = (worldToWrist * modelMatrix * vec4(transformed, 1.0)).xyz * 0.01;
    #endif
  }
`;

const fragmentShader = /* glsl */ `
  uniform vec4 mainColor;
  uniform vec4 edgeColor;
  uniform float edgePower;
  uniform float noiseScale;
  uniform float noiseStrength;
  varying vec2 surfaceUv;
  varying vec3 surfaceViewNormal;
  varying vec3 surfaceViewPosition;

  #ifdef HAND_SURFACE
  uniform vec3 fadeCenter;
  uniform vec3 fadeScale;
  uniform float fadeStart;
  uniform float fadeSize;
  uniform sampler2D fingerMask;
  uniform vec4 fingerColors[5];

  varying vec3 wristPositionMeters;
  #else
  uniform sampler2D fadeMask;
  #endif

  // Deterministic 2D hash used by the Shader Graph Simple Noise node.
  float noiseHash(vec2 cell) {
    uvec2 bits = uvec2(ivec2(cell));
    bits.y ^= 1103515245u;
    uint n = (bits.x + bits.y) * bits.y;
    n ^= n >> 5u;
    n *= 0x27d4eb2du;
    return float(n >> 8u) / 16777215.0;
  }

  float valueNoise(vec2 uv) {
    vec2 cell = floor(uv);
    vec2 f = fract(uv);
    f = f * f * (3.0 - 2.0 * f);
    float bottom = mix(noiseHash(cell), noiseHash(cell + vec2(1.0, 0.0)), f.x);
    float top = mix(noiseHash(cell + vec2(0.0, 1.0)), noiseHash(cell + vec2(1.0, 1.0)), f.x);
    return mix(bottom, top, f.y);
  }
  float fadeWithNoise(float progress, float noiseAmount) {
    vec2 noiseUv = surfaceUv * noiseScale;
    float noise = 0.125 * valueNoise(noiseUv)
      + 0.25 * valueNoise(noiseUv * 0.5)
      + 0.5 * valueNoise(noiseUv * 0.25);
    return 1.0 - smoothstep(0.0, 1.0, progress + (2.0 * noise - 1.0) * noiseAmount);
  }

  void main() {
    // EdgeHighlight, shared by RimLight and Unity_Hand_Noise.
    float facing = clamp(dot(normalize(surfaceViewNormal), normalize(-surfaceViewPosition)), 0.0, 1.0);
    vec4 rim = mix(mainColor, edgeColor, pow(1.0 - facing, edgePower));

    #ifdef HAND_SURFACE
    // FadeFromCenterWithNoise uses a reversed smoothstep in Shader Graph.
    float distanceToCenter = distance(wristPositionMeters / fadeScale, fadeCenter);
    float fade = fadeWithNoise((distanceToCenter - fadeStart) / fadeSize, noiseStrength);

    // AllFingerHighlights packs one membership bit per finger in R and the strength in G.
    vec2 packedMask = texture2D(fingerMask, surfaceUv).rg;
    int fingers = int(round(packedMask.r * 255.0));
    vec4 highlight = vec4(0.0);
    for (int i = 0; i < 5; i++) {
      if ((fingers & (1 << i)) != 0) highlight += packedMask.g * fingerColors[i];
    }

    vec4 surface = vec4(mix(rim.rgb, highlight.rgb, highlight.a), max(rim.a * fade, highlight.a));
    #else
    float coverage = texture2D(fadeMask, surfaceUv).g;
    float fade = coverage;
    if (coverage > 0.0 && coverage < 1.0) {
      // Keep the black and white endpoints stable as noise comes in across the gradient.
      float noiseAmount = noiseStrength * 4.0 * coverage * (1.0 - coverage);
      fade = fadeWithNoise(1.0 - coverage, noiseAmount);
    }
    vec4 surface = vec4(rim.rgb, rim.a * fade);
    #endif
    // Both passes discard invisible pixels so they cannot hide another surface.
    if (surface.a < 1.0 / 255.0) discard;
    gl_FragColor = surface;
    #include <colorspace_fragment>
  }
`;

function rimSurface(name, uniforms, defines = {}) {
  const parameters = {
    defines,
    uniforms: {
      mainColor: { value: color("_MainColor") },
      edgeColor: { value: color("_EdgeColor") },
      edgePower: { value: Number(property("_EdgeHighlightPower")) },
      noiseScale: { value: Number(property("_NoiseScale")) },
      noiseStrength: { value: Number(property("_NoiseStrength")) },
      ...uniforms,
    },
    vertexShader,
    fragmentShader,
    transparent: true,
    toneMapped: false,
  };
  return {
    color: new ShaderMaterial({ ...parameters, name, depthWrite: false }),
    depth: new ShaderMaterial({
      ...parameters, name: name + " Depth", colorWrite: false, blending: NoBlending,
    }),
  };
}

function applySkinnedSurface(mesh, { color, depth }, depthOrder) {
  mesh.material = color;
  mesh.frustumCulled = false;
  mesh.renderOrder = depthOrder + 1;

  const depthMesh = mesh.clone(false);
  depthMesh.material = depth;
  depthMesh.renderOrder = depthOrder;
  depthMesh.onBeforeRender = mesh.onBeforeRender;
  mesh.parent.add(depthMesh);
}

export function applyHandShader(object, wrist, fingerMask) {
  const surface = rimSurface("Unity Hand Medium", {
    worldToWrist: { value: new Matrix4() },
    fadeCenter: { value: new Vector3(...channels("_FadeCenter").slice(0, 3)) },
    fadeScale: { value: new Vector3(...channels("_FadeScale").slice(0, 3)) },
    fadeStart: { value: Number(property("_FadeStart")) },
    fadeSize: { value: Number(property("_FadeSize")) },
    fingerMask: { value: fingerMask },
    fingerColors: { value: ["_ThumbColor", "_FingerColor_1", "_FingerColor_2", "_FingerColor_3", "_FingerColor_4"].map(color) },
  }, { HAND_SURFACE: 1 });

  const skinnedMeshes = [];
  object.traverse((node) => {
    if (node.isSkinnedMesh) skinnedMeshes.push(node);
  });
  for (const mesh of skinnedMeshes) {
    mesh.onBeforeRender = () => surface.color.uniforms.worldToWrist.value.copy(wrist.matrixWorld).invert();
    // The body color is already in the framebuffer when the hands are blended.
    applySkinnedSurface(mesh, surface, 3);
  }
}

export function applyBodyShader(mesh, mask) {
  const surface = rimSurface("SMPL Body", { fadeMask: { value: mask } });
  applySkinnedSurface(mesh, surface, 1);
}
